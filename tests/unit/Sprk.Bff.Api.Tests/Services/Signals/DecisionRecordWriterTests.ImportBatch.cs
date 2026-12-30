using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Services.Signals;

/// <summary>
/// spaarke-data-onboarding-r1 task 036c (FR-03): <see cref="DecisionRecordWriter.WriteImportBatchDecisionAsync"/>, the import batch approval's
/// keyed entry with a derived record id, its catalog code (<see cref="DecisionActionCatalog.TryGetOnboarding"/>) and item (a): a record filed
/// under a batch is owned by the configured approver team, whatever assignee the request names.
/// </summary>
public sealed partial class DecisionRecordWriterTests
{
    private static readonly Guid IbBatch = Guid.Parse("0036c000-0000-4000-8000-0000000000b1");
    private static readonly Guid IbApprover = Guid.Parse("0036c000-0000-4000-8000-0000000000a1");
    private static readonly Guid IbOtherApprover = Guid.Parse("0036c000-0000-4000-8000-0000000000a2");
    private static readonly Guid IbStager = Guid.Parse("0036c000-0000-4000-8000-0000000000c1");
    private static readonly Guid IbValidator = Guid.Parse("0036c000-0000-4000-8000-0000000000c2");
    private static readonly Guid IbFile = Guid.Parse("0036c000-0000-4000-8000-0000000000f1");
    private static readonly Guid IbApproverTeam = Guid.Parse("0036c000-0000-4000-8000-0000000000e1");
    private const string IbReportHash = "ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef0123456789";
    private const string IbPolicyHash = "1111111111111111111111111111111111111111111111111111111111111111";
    private static readonly DateTime IbValidatedOn = new(2026, 12, 9, 8, 0, 0, DateTimeKind.Utc);

    private static readonly Guid IbCreator = Guid.Parse("0036c000-0000-4000-8000-0000000000d1");
    private static readonly Guid IbRequester = Guid.Parse("0036c000-0000-4000-8000-0000000000d2");

    private static ImportBatchDecisionRecordRequest Approval(
        Guid? approver = null, bool fourEyes = true, Guid? stagedBy = null, IReadOnlyList<Guid?>? runPersons = null, DateTime? validatedOn = null) => new(
        IbBatch, approver ?? IbApprover, IbReportHash, 3, IbPolicyHash,
        stagedBy ?? IbStager, runPersons ?? [IbStager, IbValidator], fourEyes, IbFile, validatedOn ?? IbValidatedOn,
        CreatedBy: IbCreator, PolicyRequestedBy: IbRequester);

    private static Harness ImportBatchHarness() => WithBillingLookups(new Harness());

    // ── The record ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036c: a batch approval writes ONE approval record under the batch, with the approver, the hashes, the stagers and four-eyes")]
    public async Task ImportBatch_WritesOneApprovalRecord_StatingWhatWasApproved()
    {
        var h = ImportBatchHarness();

        var result = await h.Writer.WriteImportBatchDecisionAsync(Approval());

        h.Created.Should().ContainSingle();
        var row = h.Row;
        row.GetAttributeValue<string>("sprk_actioncode").Should().Be(ImportBatchStore.ApprovalActionCode);
        row.GetAttributeValue<OptionSetValue>("sprk_decisionoutcome").Value.Should().Be(ImportBatchStore.ApprovalAuthorizedOutcome,
            "the batch store accepts only an Authorized record as the approval link");
        row.GetAttributeValue<EntityReference>("sprk_regardingimportbatch").Should().BeEquivalentTo(new EntityReference("sprk_importbatch", IbBatch));
        row.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(IbApprover);
        result.RecordId.Should().Be(row.Id).And.NotBe(Guid.Empty, "the record id is derived from the key (known before the create)");
        result.ConfirmedByUserId.Should().Be(IbApprover);
        result.AlreadyRecorded.Should().BeFalse();

        var facts = JsonDocument.Parse(row.GetAttributeValue<string>("sprk_factsnapshot")).RootElement.ToString();
        facts.Should().Contain(IbReportHash.ToLowerInvariant()).And.Contain(IbPolicyHash).And.Contain(IbStager.ToString())
            .And.Contain(IbValidator.ToString()).And.Contain("\"fourEyes\"");
    }

    [Theory(DisplayName = "035: the record always states the approved fallback team: the lower-case id, or null for none")]
    [InlineData("03500000-0000-4000-8000-0000000000AB", "03500000-0000-4000-8000-0000000000ab")]
    [InlineData(null, null)]
    public async Task ImportBatch_StatesTheFallbackTeam(string? team, string? stated)
    {
        var h = ImportBatchHarness();

        await h.Writer.WriteImportBatchDecisionAsync(Approval() with
        {
            FallbackTeamId = team is null ? null : Guid.Parse(team),
            FallbackTeamBy = team is null ? null : IbRequester,
        });

        using var snapshot = JsonDocument.Parse(h.Row.GetAttributeValue<string>("sprk_factsnapshot"));
        snapshot.RootElement.GetProperty("facts").GetProperty("fallbackTeam").GetString().Should().Be(stated);
    }

    [Fact(DisplayName = "035: the empty id is no fallback team: refused, nothing is written")]
    public async Task ImportBatch_TheEmptyFallbackTeam_IsRefused()
    {
        var h = ImportBatchHarness();

        await h.Writer.Invoking(w => w.WriteImportBatchDecisionAsync(Approval() with { FallbackTeamId = Guid.Empty, FallbackTeamBy = IbRequester }))
            .Should().ThrowAsync<DecisionRecordRefusedException>();

        h.Created.Should().BeEmpty();
    }

    [Fact(DisplayName = "035: the fallback team is an additive fact: the content hash does not change with it")]
    public void ImportBatch_TheFallbackTeam_IsOutsideTheHash() =>
        DecisionRecordWriter.ImportBatchDecisionHash(Approval() with { FallbackTeamId = IbFile, FallbackTeamBy = IbRequester })
            .Should().Be(DecisionRecordWriter.ImportBatchDecisionHash(Approval()));

    [Theory(DisplayName = "035: the record states who chose the fallback team or cleared it, also with none chosen; null when nobody is recorded")]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ImportBatch_StatesWhoChoseTheFallbackTeam(bool team, bool recorded)
    {
        var h = ImportBatchHarness();

        await h.Writer.WriteImportBatchDecisionAsync(
            Approval() with { FallbackTeamId = team ? IbFile : null, FallbackTeamBy = recorded ? IbRequester : null });

        using var snapshot = JsonDocument.Parse(h.Row.GetAttributeValue<string>("sprk_factsnapshot"));
        snapshot.RootElement.GetProperty("facts").GetProperty("fallbackTeamBy").GetString().Should().Be(recorded ? IbRequester.ToString() : null);
    }

    [Fact(DisplayName = "035: with four-eyes off, a team whose chooser is not recorded, or is the approver, is written")]
    public async Task ImportBatch_FourEyesOff_WhoChoseTheTeam_IsStatedOnly()
    {
        foreach (var by in new Guid?[] { null, IbApprover })
        {
            var h = ImportBatchHarness();
            await h.Writer.WriteImportBatchDecisionAsync(Approval(fourEyes: false) with { FallbackTeamId = IbFile, FallbackTeamBy = by });
            h.Created.Should().ContainSingle();
        }
    }

    [Fact(DisplayName = "036c: the approval's code is an onboarding code only: the Signals, billing and Procedure catalogs do not know it")]
    public void ImportBatch_TheCode_IsInTheOnboardingSetOnly()
    {
        DecisionActionCatalog.TryGetOnboarding(ImportBatchStore.ApprovalActionCode, out var definition).Should().BeTrue();
        definition.Gate.Should().NotBeNull();
        DecisionActionCatalog.TryGet(ImportBatchStore.ApprovalActionCode, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetBilling(ImportBatchStore.ApprovalActionCode, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetRecordProcedure(ImportBatchStore.ApprovalActionCode, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetOnboarding("onboarding.batch.reject", out _).Should().BeFalse();
    }

    [Fact(DisplayName = "036c: a retry of the same approval finds the first record and writes nothing")]
    public async Task ImportBatch_ARetry_FindsTheRecord_AndWritesNothing()
    {
        var h = ImportBatchHarness();
        var first = await h.Writer.WriteImportBatchDecisionAsync(Approval());

        var again = await h.Writer.WriteImportBatchDecisionAsync(Approval());

        h.Created.Should().ContainSingle();
        again.AlreadyRecorded.Should().BeTrue();
        again.RecordId.Should().Be(first.RecordId);
        again.ConfirmedByUserId.Should().Be(IbApprover);
    }

    [Fact(DisplayName = "036c review F1: another approver of the same report and cycle writes their OWN record (another key), never refused by the first")]
    public async Task ImportBatch_AnotherApprover_OfTheSameReport_WritesTheirOwnRecord()
    {
        var h = ImportBatchHarness();
        var first = await h.Writer.WriteImportBatchDecisionAsync(Approval());

        var second = await h.Writer.WriteImportBatchDecisionAsync(Approval(approver: IbOtherApprover));

        second.AlreadyRecorded.Should().BeFalse();
        second.RecordId.Should().NotBe(first.RecordId);
        h.Created.Should().HaveCount(2);
    }

    [Fact(DisplayName = "036c review F1: the same approver in a later validation cycle writes a new record")]
    public async Task ImportBatch_TheSameApprover_InALaterCycle_WritesANewRecord()
    {
        var h = ImportBatchHarness();
        var first = await h.Writer.WriteImportBatchDecisionAsync(Approval());

        var second = await h.Writer.WriteImportBatchDecisionAsync(Approval(validatedOn: IbValidatedOn.AddHours(2)));

        second.AlreadyRecorded.Should().BeFalse();
        second.RecordId.Should().NotBe(first.RecordId);
        h.Created.Should().HaveCount(2);
    }

    [Fact(DisplayName = "036c: the same approver in the same cycle with other content (four-eyes toggled) is refused as other content; nothing is written")]
    public async Task ImportBatch_TheSameKey_WithOtherContent_IsRefused()
    {
        var h = ImportBatchHarness();
        await h.Writer.WriteImportBatchDecisionAsync(Approval());

        var ex = (await h.Writer.Invoking(w => w.WriteImportBatchDecisionAsync(Approval(fourEyes: false)))
            .Should().ThrowAsync<DecisionRecordRefusedException>()).Which;

        ex.IsOtherContent.Should().BeTrue();
        h.Created.Should().ContainSingle();
    }

    [Fact(DisplayName = "036c review F1 must-fire: an approval with no validation cycle is refused; nothing is written")]
    public async Task ImportBatch_NoValidationCycle_IsRefused()
    {
        var h = ImportBatchHarness();

        var ex = (await h.Writer.Invoking(w => w.WriteImportBatchDecisionAsync(Approval() with { ValidatedOn = default }))
            .Should().ThrowAsync<DecisionRecordRefusedException>()).Which;

        ex.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        h.Created.Should().BeEmpty();
    }

    [Fact(DisplayName = "036c review F1: the key names the report, version, policy, approver and validation cycle; the batch prefix holds")]
    public void ImportBatch_TheKey_CoversTheApprovalAttempt()
    {
        Guid Key(string report = IbReportHash, int version = 3, string policy = IbPolicyHash, Guid? approver = null, DateTime? cycle = null) =>
            ImportBatchDecisionKey.IdOf(IbBatch, report, version, policy, approver ?? IbApprover, cycle ?? IbValidatedOn);
        var key = Key();

        Key(report: IbReportHash.ToLowerInvariant()).Should().Be(key, "hash casing is not part of the key");
        Key().Should().Be(key, "a retry of the same attempt converges");
        Key(report: "00" + IbReportHash[2..]).Should().NotBe(key);
        Key(version: 4).Should().NotBe(key);
        Key(policy: "22" + IbPolicyHash[2..]).Should().NotBe(key);
        Key(approver: IbOtherApprover).Should().NotBe(key, "another approver is another attempt");
        Key(cycle: IbValidatedOn.AddSeconds(1)).Should().NotBe(key, "a re-validation is another cycle");
        ImportBatchDecisionKey.Of(IbBatch, IbReportHash, 3, IbPolicyHash, IbApprover, IbValidatedOn)
            .Should().StartWith($"onboarding-dr-sprk_importbatch-{IbBatch:D}-");
    }

    [Theory(DisplayName = "036c must-fire: with four-eyes on, the writer refuses an approver who staged or validated the batch, or an unknown stager")]
    [InlineData("approver-is-stager")]
    [InlineData("approver-ran-a-stage")]
    [InlineData("stager-unknown")]
    [InlineData("a-run-without-a-person")]
    [InlineData("no-run")]
    [InlineData("approver-is-creator")]
    [InlineData("approver-wrote-the-request")]
    [InlineData("creator-unknown")]
    [InlineData("request-author-unknown")]
    [InlineData("approver-chose-the-fallback-team")]
    [InlineData("approver-cleared-the-fallback-team")]
    [InlineData("fallback-team-chooser-unknown")]
    [InlineData("fallback-team-chooser-empty")]
    public async Task ImportBatch_FourEyesOn_RefusesTheStagerAndUnknownPersons(string shape)
    {
        var h = ImportBatchHarness();
        var request = shape switch
        {
            "approver-is-creator" => Approval() with { CreatedBy = IbApprover },
            "approver-wrote-the-request" => Approval() with { PolicyRequestedBy = IbApprover },
            "creator-unknown" => Approval() with { CreatedBy = null },
            "request-author-unknown" => Approval() with { PolicyRequestedBy = Guid.Empty },
            "approver-chose-the-fallback-team" => Approval() with { FallbackTeamId = IbFile, FallbackTeamBy = IbApprover },
            "approver-cleared-the-fallback-team" => Approval() with { FallbackTeamBy = IbApprover },
            "fallback-team-chooser-unknown" => Approval() with { FallbackTeamId = IbFile },
            "fallback-team-chooser-empty" => Approval() with { FallbackTeamBy = Guid.Empty },
            "approver-is-stager" => Approval(stagedBy: IbApprover),
            "approver-ran-a-stage" => Approval(runPersons: [IbStager, IbApprover]),
            "stager-unknown" => Approval() with { StagedBy = null },
            "a-run-without-a-person" => Approval(runPersons: [IbStager, null]),
            _ => Approval(runPersons: []),
        };

        var ex = (await h.Writer.Invoking(w => w.WriteImportBatchDecisionAsync(request)).Should().ThrowAsync<DecisionRecordRefusedException>()).Which;

        ex.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        h.Created.Should().BeEmpty();
    }

    [Fact(DisplayName = "036c must-not-fire: with four-eyes off, the stager may approve and the record says four-eyes was off")]
    public async Task ImportBatch_FourEyesOff_RecordsTheStagerAndThatFourEyesWasOff()
    {
        var h = ImportBatchHarness();

        await h.Writer.WriteImportBatchDecisionAsync(Approval(approver: IbStager, fourEyes: false, runPersons: [IbStager, null]));

        var facts = JsonDocument.Parse(h.Row.GetAttributeValue<string>("sprk_factsnapshot")).RootElement.ToString();
        facts.Should().Contain("\"off\"").And.Contain(IbStager.ToString());
    }

    [Theory(DisplayName = "049 (uac-r2 DEF-45): the record states the two-person setting, the batch's creator and the approver, with the setting on and off")]
    [InlineData(true, "on")]
    [InlineData(false, "off")]
    public async Task ImportBatch_StatesTheSettingTheCreatorAndTheApprover_OnAndOff(bool fourEyes, string stated)
    {
        var h = ImportBatchHarness();

        await h.Writer.WriteImportBatchDecisionAsync(Approval(fourEyes: fourEyes));

        using var snapshot = JsonDocument.Parse(h.Row.GetAttributeValue<string>("sprk_factsnapshot"));
        var facts = snapshot.RootElement.GetProperty("facts");
        using var all = new FluentAssertions.Execution.AssertionScope();
        facts.GetProperty("fourEyes").GetString().Should().Be(stated);
        facts.GetProperty("createdBy").GetString().Should().Be(IbCreator.ToString());
        facts.GetProperty("approver").GetString().Should().Be(IbApprover.ToString());
        h.Row.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(IbApprover);
    }

    // ── Item (a): the approver team owns it; an assignee never moves it ─────────────────────────────────────────────────────

    /// <summary>The batch, its approver team (by name and unit, as task 036a configures it) and an assignee in ANOTHER unit.</summary>
    private static Directory ApproverTeamWorld()
    {
        var directory = Directory.Standard();
        directory.CustomerBusinessUnitSetting = Directory.ChildBu.ToString();
        directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamNameKey] = "Onboarding Batch Approvers";
        directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverBusinessUnitIdKey] = Directory.ChildBu.ToString();
        return directory
            .WithRecord("sprk_importbatch", IbBatch, Directory.ChildBu, extra: new() { ["ownerid"] = new EntityReference("systemuser", Guid.NewGuid()) })
            .WithTeam(IbApproverTeam, Directory.ChildBu, isDefault: false, teamType: 0, "Onboarding Batch Approvers")
            .WithUser(AssigneeUser, AssigneeOid, Directory.GeneralBu);
    }

    [Fact(DisplayName = "036c item (a) must-fire: a record filed under a batch with an assignee is still the approver team's")]
    public async Task ImportBatch_ARecordUnderTheBatchWithAnAssignee_IsOwnedByTheApproverTeam()
    {
        var h = new Harness(realResolver: ApproverTeamWorld().Resolver());

        var owner = await h.Writer.ResolveOwnerAsync(
            Request(noCore: true, subject: new DecisionRecordRef("sprk_importbatch", IbBatch), assignee: AssigneeUser));

        owner.Resolution.OwningTeamId.Should().Be(IbApproverTeam, "the assignee's team (GeneralTeam) must not own a batch's record");
    }

    [Fact(DisplayName = "036c item (a) control: the assignee rule still applies to a personal To Do")]
    public async Task ImportBatch_TheAssigneeRule_StillAppliesToAPersonalToDo()
    {
        var h = new Harness(realResolver: PersonalToDoWorld().Resolver());

        var owner = await h.Writer.ResolveOwnerAsync(
            Request(noCore: true, subject: new DecisionRecordRef("sprk_todo", TodoId), assignee: AssigneeUser));

        owner.Resolution.OwningTeamId.Should().Be(Directory.GeneralTeam);
    }
}
