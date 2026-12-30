using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Text;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Services.Rules.Release;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Recalculation;

/// <summary>
/// Task 413a-4 (413a-3 notes section 12): <c>notSelectedCount</c> in the <c>/2</c> report and the store round trip; and the fold of the
/// engine Task predicates into <see cref="EngineTaskRow"/> with each caller's behaviour kept (the empty-Action refusal and the type code).
/// </summary>
public class ChangeSetNotSelectedCountTests
{
    private static Guid FileId => ReleaseManifestRow.RecalculationReportFileIdFor(ChangeSets.RunId);

    [Fact(DisplayName = "413a-4 (must-fire): the not-selected count survives the store round trip, in the report, never as a row column")]
    public async Task TheNotSelectedCount_RoundTrips()
    {
        var rig = new ChangeSetStoreRig();
        var set = ChangeSets.Mixed() with { NotSelectedCount = 1 };
        set.ErrorCount.Should().BeGreaterThanOrEqualTo(1);

        (await rig.SaveAsync(set)).Outcome.Should().Be(ChangeSetSaveOutcome.Stored);
        var loaded = await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None);

        loaded.Outcome.Should().Be(ChangeSetLoadOutcome.Found);
        loaded.ChangeSet!.NotSelectedCount.Should().Be(1);
        rig.BlobTexts().Single().Should().Contain("\"notSelectedCount\":1");
        rig.Rows.Rows.Values.Single().Attributes.Keys.Should().NotContain(k => k.Contains("notselected", StringComparison.OrdinalIgnoreCase));
    }

    [Fact(DisplayName = "413a-4 (must-not-fire): a /2 report written before the field reads as 0")]
    public async Task AReportWithoutTheField_ReadsAsZero()
    {
        var rig = new ChangeSetStoreRig();
        await rig.SaveAsync(ChangeSets.Mixed());
        var text = rig.BlobTexts().Single();
        text.Should().Contain("\"notSelectedCount\":0");
        ReplaceReport(rig, Encoding.UTF8.GetBytes(text.Replace(",\"notSelectedCount\":0", string.Empty, StringComparison.Ordinal)));

        var loaded = await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None);

        loaded.Outcome.Should().Be(ChangeSetLoadOutcome.Found);
        loaded.ChangeSet!.NotSelectedCount.Should().Be(0);
    }

    [Theory(DisplayName = "413a-4 (must-fire): a negative not-selected count, or one above the error count, is invalid in the report and in the model")]
    [InlineData(-1)]
    [InlineData(99)]
    public async Task ANotSelectedCountOutOfRange_IsInvalid(int count)
    {
        (ChangeSets.Mixed() with { NotSelectedCount = count }).Problem().Should().NotBeNull();

        var rig = new ChangeSetStoreRig();
        await rig.SaveAsync(ChangeSets.Mixed());
        var text = rig.BlobTexts().Single().Replace("\"notSelectedCount\":0", $"\"notSelectedCount\":{count}", StringComparison.Ordinal);
        ReplaceReport(rig, Encoding.UTF8.GetBytes(text));

        (await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None)).Outcome.Should().Be(ChangeSetLoadOutcome.Invalid);
    }

    [Fact(DisplayName = "405ad must-not-fire: a report an earlier build wrote, without the counts of the Actions that are not calculated, is read, with none; a set without them writes the same report as before")]
    public async Task AReportWithoutTheNotCalculatedCounts_IsRead()
    {
        // The whole report as the build before the counts wrote it, byte for byte.
        var earlier = $"{{\"schema\":\"spaarke.rules.recalculation-report/2\",\"runId\":\"{ChangeSets.RunId:D}\",\"releaseId\":\"{ChangeSets.Release}\",\"claimOnlyCount\":0,\"items\":[],\"notSelectedCount\":0,\"origin\":\"release\"}}";
        var set = ChangeSets.Of([]) with { ErrorCount = 1, Origin = ChangeSetOrigin.Release };
        var rig = new ChangeSetStoreRig();
        await rig.SaveAsync(set);
        rig.BlobTexts().Single().Should().Be(earlier);
        ReplaceReport(rig, Encoding.UTF8.GetBytes(earlier));

        var loaded = await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None);

        loaded.Outcome.Should().Be(ChangeSetLoadOutcome.Found);
        loaded.ChangeSet!.NotCalculated.Should().BeEmpty();
        loaded.ChangeSet.NotCalculatedText.Should().BeNull();
    }

    [Theory(DisplayName = "405ad must-fire: a report with an unknown reason, no number or a missing entry is not read")]
    [InlineData("{\"code\":\"another\",\"count\":1}")]
    [InlineData("{\"code\":\"rules.recalc.right_link_mismatch\",\"count\":0}")]
    [InlineData("{\"count\":1}")]
    [InlineData("null")]
    [InlineData("{\"code\":\"rules.recalc.right_link_mismatch\",\"count\":1},{\"code\":\"rules.recalc.right_link_mismatch\",\"count\":1}")]
    public async Task AReportWithOtherCounts_IsInvalid(string entries)
    {
        var rig = new ChangeSetStoreRig();
        await rig.SaveAsync(ChangeSets.Mixed() with { NotCalculated = [new NotCalculatedActions(ActionEvaluationCodes.RightLinkMismatch, 3)] });
        var text = rig.BlobTexts().Single();
        const string Stored = "{\"code\":\"rules.recalc.right_link_mismatch\",\"count\":3}";
        text.Should().Contain(Stored);
        (await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None)).ChangeSet!.NotCalculated.Single().Count.Should().Be(3);
        ReplaceReport(rig, Encoding.UTF8.GetBytes(text.Replace(Stored, entries, StringComparison.Ordinal)));

        (await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None)).Outcome.Should().Be(ChangeSetLoadOutcome.Invalid);
    }

    // ── The predicate fold (task 413a-4 clean-up) ──

    private static readonly Guid Action = Guid.Parse("413a4000-0000-4000-8000-0000000000a1");

    private static Entity Task(Guid action, string member = "m1", int version = 1, string? typeCode = "US.PAT.OA", Guid? app = null)
    {
        var row = new Entity(EngineEventColumns.Table, Guid.NewGuid())
        {
            [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
            [EngineEventColumns.RuleKey] = "US-PAT-OA-3MO",
            [EngineEventColumns.RuleVersion] = version.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [EngineEventColumns.MemberKey] = member,
            [EngineEventColumns.IntentKey] = IntentId.Compute(action.ToString("D"), "US-PAT-OA-3MO", 1, IntentKind.CreateTask, member),
            ["createdby"] = new EntityReference("systemuser", app ?? RecalculationWorld.App),
        };
        foreach (var stamp in new[] { EngineEventColumns.ReleaseId, EngineEventColumns.ContentHash })
            row[stamp] = "x";
        if (typeCode is not null)
            row[CreateTaskHandler.TypeCodeColumn] = typeCode;
        return row.Sealed();
    }

    [Fact(DisplayName = "413a-4 fold (must-not-fire): EngineTaskOrigin and EngineTaskRow agree on an engine Task and its creating version")]
    public void TheFoldedPredicates_Agree()
    {
        var task = Task(Action, version: 3);
        EngineEventColumns.IsEngineStamped(task).Should().BeTrue("the fixture is a stamped engine row");

        EngineTaskRow.IsCreateTaskRowOf(task.Verified(RecalculationWorld.App), Action).Should().BeTrue();
        EngineTaskOrigin.IsCreateTaskRowOf(task.Verified(RecalculationWorld.App), Action).Should().BeTrue();
        EngineTaskOrigin.OwnVersionOf(task.Verified(RecalculationWorld.App), Action).Should().Be(1).And.Be(EngineTaskRow.CreatingVersionOf(task.Verified(RecalculationWorld.App), Action));
        EngineTaskOrigin.IsCreatedBy(task, RecalculationWorld.App).Should().Be(EngineTaskRow.IsAppCreated(task, RecalculationWorld.App)).And.BeTrue();
        EngineTaskOrigin.MaxRuleVersion.Should().Be(EngineTaskRow.MaxRuleVersion);
        EngineTaskOrigin.CreatedByColumn.Should().Be("createdby");
    }

    [Fact(DisplayName = "413a-4 fold (must-fire): the kept variants: EngineTaskOrigin refuses an empty Action id; only EngineTaskRow requires the type code")]
    public void TheKeptVariants_StillDiffer()
    {
        var empty = Task(Guid.Empty);
        EngineTaskRow.CreatingVersionOf(empty.Verified(RecalculationWorld.App), Guid.Empty).Should().Be(1, "EngineTaskRow never refused an empty Action id");
        EngineTaskOrigin.IsCreateTaskRowOf(empty.Verified(RecalculationWorld.App), Guid.Empty).Should().BeFalse();
        EngineTaskOrigin.OwnVersionOf(empty.Verified(RecalculationWorld.App), Guid.Empty).Should().BeNull();
        EngineTaskOrigin.IsCreateTaskIntentOf(empty.GetAttributeValue<string>(EngineEventColumns.IntentKey), Guid.Empty, "US-PAT-OA-3MO", 1, "m1").Should().BeFalse();

        var untyped = Task(Action, typeCode: null);
        EngineTaskRow.IsCreateTaskRowOf(untyped.Verified(RecalculationWorld.App), Action).Should().BeFalse("recalculation requires the type code (uac-r2 pass 2)");
        EngineTaskOrigin.IsCreateTaskRowOf(untyped.Verified(RecalculationWorld.App), Action).Should().BeTrue("the completion and close paths never asked for one");
    }

    [Fact(DisplayName = "413a-4 fold (must-fire): another Action, another member, a version beyond the cap, and a blank key fail in both")]
    public void TheCommonRefusals_HoldInBoth()
    {
        var other = Guid.Parse("413a4000-0000-4000-8000-0000000000a2");
        var task = Task(Action);
        EngineTaskRow.IsCreateTaskRowOf(task.Verified(RecalculationWorld.App), other).Should().BeFalse();
        EngineTaskOrigin.IsCreateTaskRowOf(task.Verified(RecalculationWorld.App), other).Should().BeFalse();

        var moved = Task(Action);
        moved[EngineEventColumns.MemberKey] = "m2";
        moved.Sealed();
        EngineTaskRow.IsCreateTaskRowOf(moved.Verified(RecalculationWorld.App), Action).Should().BeFalse();
        EngineTaskOrigin.IsCreateTaskRowOf(moved.Verified(RecalculationWorld.App), Action).Should().BeFalse();

        var capped = Task(Action, version: EngineTaskRow.MaxRuleVersion + 1);
        EngineTaskRow.IsCreateTaskRowOf(capped.Verified(RecalculationWorld.App), Action).Should().BeFalse();
        EngineTaskOrigin.IsCreateTaskRowOf(capped.Verified(RecalculationWorld.App), Action).Should().BeFalse();

        EngineTaskRow.CreatingVersionOf(" ", Action, "US-PAT-OA-3MO", 1, "m1").Should().BeNull();
        EngineTaskRow.CreatingVersionOf(task.GetAttributeValue<string>(EngineEventColumns.IntentKey), Action, " ", 1, "m1").Should().BeNull();
    }

    private static void ReplaceReport(ChangeSetStoreRig rig, byte[] bytes)
    {
        var (container, name) = rig.Files.Gateway.Names.Single();
        rig.Files.Gateway.Get(container, name)!.Content = bytes;
        rig.Files.Dataverse.Rows[FileId][StoredFileSchema.Sha256] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
    }
}
