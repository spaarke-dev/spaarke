// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarke-data-onboarding-r1 task 036a (uac-r2 rulings 2026-12-08) — an import batch (sprk_importbatch) is an
//     ownership parent whose answer is the configured batch approver team, for every row filed under it: the approval Decision
//     Record (no core, the batch as subject), the report StoredFile and the stage runs (sprk_processingjob). Decided INSIDE
//     RecordOwnershipResolver, after secure-if-any, fail closed (RecordOwnerRefusal.ImportBatchApproverTeamUnresolved) when the
//     team is unset, missing, ambiguous or outside the customer's main business-unit subtree, with one answer on the create
//     question (DecisionRecordWriter.OwnershipContextOf) and the existing-row question (RecordOwnershipContext.ForExistingRowAsync).
//
// Doubles are module boundaries only (ADR-038 §4): the REAL resolver over OwnershipDirectory.

using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

[Trait("status", "new")]
public sealed class ImportBatchDecisionOwnerTests
{
    private static readonly Guid ApproverTeam = Guid.Parse("0036a000-0000-4000-8000-0000000000a1");
    private static readonly Guid SecondApproverTeam = Guid.Parse("0036a000-0000-4000-8000-0000000000a2");
    private static readonly Guid Batch = Guid.Parse("0036a000-0000-4000-8000-0000000000b1");
    private const string ApproverTeamName = "Onboarding Batch Approvers";

    private readonly Directory _directory = Directory.Standard();

    public ImportBatchDecisionOwnerTests()
    {
        // The customer's main unit: "Spaarke Business Unit 1" (ChildBu), where the migration application user sits on DEV.
        _directory.CustomerBusinessUnitSetting = Directory.ChildBu.ToString();

        // The batch as task 011's schema and the onboarding job write it: user-owned (the migration application user), filed under
        // nothing that is an ownership parent (its sprk_approval / sprk_crosswalksignoff lookups name Decision Records).
        _directory.WithRecord(ImportBatch, Batch, Directory.ChildBu, extra: new()
        {
            ["ownerid"] = new EntityReference("systemuser", Guid.NewGuid()),
        });

        // Near misses with the approver name in the same unit, inserted BEFORE the real team: an Access team, an Entra-group team and
        // a default team. A query that dropped teamtype = 0 or isdefault = false matches two rows (or a decoy first) and refuses.
        _directory
            .WithTeam(Guid.NewGuid(), Directory.ChildBu, isDefault: false, teamType: 1, ApproverTeamName)
            .WithTeam(Guid.NewGuid(), Directory.ChildBu, isDefault: false, teamType: 2, ApproverTeamName)
            .WithTeam(Guid.NewGuid(), Directory.ChildBu, isDefault: true, teamType: 0, ApproverTeamName);
    }

    private const string ImportBatch = "sprk_importbatch";

    private RecordOwnershipResolver Resolver() => _directory.Resolver();

    private void ConfigureByName(string name = ApproverTeamName, Guid? businessUnit = null)
    {
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamNameKey] = name;
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverBusinessUnitIdKey] = (businessUnit ?? Directory.ChildBu).ToString();
    }

    private void TheApproverTeamExists(Guid? businessUnit = null) =>
        _directory.WithTeam(ApproverTeam, businessUnit ?? Directory.ChildBu, isDefault: false, teamType: 0, ApproverTeamName);

    /// <summary>The batch approval as its writer asks it: no core, the batch as subject, the approver as the deciding user.</summary>
    private static DecisionRecordRequest Approval(params DecisionRecordRef[] signalSubjects) => new(
        Guid.NewGuid(), Guid.NewGuid(), Core: null, ItemSubject: new DecisionRecordRef(ImportBatch, Batch),
        ConfirmedByUserId: Directory.CallerUserId, DecidedOn: null, Steps: [], FollowOns: [], GateTier: null, ResolvedSignalIds: [],
        FactValues: new Dictionary<string, object?>(), DeciderRole: null, Because: null, Reason: null,
        SignalSubjects: signalSubjects.Length == 0 ? null : signalSubjects);

    /// <summary>The create question (no core: the batch derives no core stamp, CoreAncestorResolver NoAncestor).</summary>
    private static RecordOwnershipContext CreateQuestion(DecisionRecordRequest request) =>
        DecisionRecordWriter.OwnershipContextOf(request, []);

    private static Task<RecordOwnerResolution> Ask(RecordOwnershipResolver resolver, RecordOwnershipContext context) =>
        resolver.ResolveOwnerAsync(context, CancellationToken.None);

    // ── 1. Must not fire: the team resolves ───────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036a must-not-fire: the configured approver team (name + business unit) owns a no-core import batch Decision Record")]
    public async Task TheTeamResolves_ByNameAndBusinessUnit_ItOwnsTheRecord()
    {
        ConfigureByName();
        TheApproverTeamExists();

        var context = CreateQuestion(Approval());
        var answer = await Ask(Resolver(), context);

        context.Parents.Should().Equal(new RecordOwnershipParent(ImportBatch, Batch));
        answer.IsOwned.Should().BeTrue(answer.Reason);
        answer.OwningTeamId.Should().Be(ApproverTeam);
        answer.IsSecureOwner.Should().BeFalse();
        answer.OwningTeamId.Should().NotBe(Directory.ChildTeam, "never the batch's business unit's default team");
        answer.CreatedByPerson.Should().Be(Directory.CallerUserId, "the approver is recorded as the person who asked, deciding nothing");
    }

    [Fact(DisplayName = "036a must-not-fire: the approver team configured by id owns the record (the id is preferred)")]
    public async Task TheTeamResolves_ById()
    {
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey] = ApproverTeam.ToString();
        TheApproverTeamExists();

        var answer = await Ask(Resolver(), CreateQuestion(Approval()));

        answer.OwningTeamId.Should().Be(ApproverTeam, answer.Reason);
    }

    [Fact(DisplayName = "036a must-not-fire: an ORDINARY other parent does not displace the approver team (secure-if-any only)")]
    public async Task AnOrdinaryParent_StillGivesTheApproverTeam()
    {
        ConfigureByName();
        TheApproverTeamExists();
        CustomerContactOwnerTests.WithTheInvoices(_directory);

        var answer = await Ask(Resolver(), CreateQuestion(Approval(new DecisionRecordRef("sprk_invoice", CustomerContactOwnerTests.OrdinaryInvoice))));

        answer.OwningTeamId.Should().Be(ApproverTeam, answer.Reason);
    }

    [Fact(DisplayName = "036a control: the rule is keyed on the import batch parent only; a no-core Decision Record about an event is unchanged")]
    public async Task ANoCoreRecordAboutAnotherSubject_IsNotTheApproverTeams()
    {
        ConfigureByName();
        TheApproverTeamExists();
        var eventId = Guid.NewGuid();
        _directory.WithRecord("sprk_event", eventId, Directory.CustomerChildBu, owningTeam: Directory.CustomerChildTeam);
        var request = Approval() with { ItemSubject = new DecisionRecordRef("sprk_event", eventId) };

        var answer = await Ask(Resolver(), CreateQuestion(request));

        answer.OwningTeamId.Should().Be(Directory.CustomerChildTeam, answer.Reason);
    }

    [Fact(DisplayName = "036a control: a record whose PRIMARY parent is another record keeps that parent's answer, though it also names the batch")]
    public async Task ACoredRecordAboutTheBatch_TakesItsCoresAnswer()
    {
        ConfigureByName();
        TheApproverTeamExists();
        var matter = Guid.NewGuid();
        _directory.WithRecord("sprk_matter", matter, Directory.CustomerChildBu, owningTeam: Directory.CustomerChildTeam);
        var request = Approval() with { Core = new DecisionRecordCore("sprk_matter", matter, Guid.NewGuid()) };

        var answer = await Ask(Resolver(), CreateQuestion(request));

        answer.OwningTeamId.Should().Be(Directory.CustomerChildTeam, answer.Reason);
    }

    // ── 1b. Must not fire: every row filed under a batch gets the same answer ─────────────────────────────────────────────

    public enum FiledUnderTheBatch
    {
        StageRunAsItsWriterAsks,
        ReportStoredFileAsItsWriterAsks,
        ContentOfTheBatch,
    }

    /// <summary>
    /// A row filed under the batch as its writer would ask: a stage run (<c>sprk_processingjob</c>) or the report StoredFile, each
    /// holding the <c>sprk_importbatch</c> lookup (task 011's schema), asked with <see cref="RecordOwnershipContext.ForRow"/>; or a
    /// content row of the batch (<see cref="RecordOwnershipContext.ContentOf"/>), which would otherwise keep its creator under a
    /// user-owned, unfiled parent.
    /// </summary>
    private static RecordOwnershipContext QuestionFor(FiledUnderTheBatch shape) => shape switch
    {
        FiledUnderTheBatch.StageRunAsItsWriterAsks => RecordOwnershipContext.ForRow(
            "sprk_processingjob", [new KeyValuePair<string, RecordOwnershipParent?>(ImportBatch, new RecordOwnershipParent(ImportBatch, Batch))]),
        FiledUnderTheBatch.ReportStoredFileAsItsWriterAsks => RecordOwnershipContext.ForRow(
            "sprk_storedfile", [new KeyValuePair<string, RecordOwnershipParent?>(ImportBatch, new RecordOwnershipParent(ImportBatch, Batch))]),
        FiledUnderTheBatch.ContentOfTheBatch => RecordOwnershipContext.ContentOf(ImportBatch, Batch),
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    [Theory(DisplayName = "036a must-not-fire: a stage run, the report StoredFile and a content row of the batch take the approver team (one answer per parent)")]
    [InlineData(FiledUnderTheBatch.StageRunAsItsWriterAsks)]
    [InlineData(FiledUnderTheBatch.ReportStoredFileAsItsWriterAsks)]
    [InlineData(FiledUnderTheBatch.ContentOfTheBatch)]
    public async Task EveryRowFiledUnderTheBatch_TakesTheApproverTeam(FiledUnderTheBatch shape)
    {
        ConfigureByName();
        TheApproverTeamExists();
        var resolver = Resolver();

        var answer = await Ask(resolver, QuestionFor(shape));
        var decision = await Ask(resolver, CreateQuestion(Approval()) with { RequestedBy = null });

        answer.IsOwned.Should().BeTrue(answer.Reason);
        answer.OwningTeamId.Should().Be(ApproverTeam);
        answer.OwningTeamId.Should().Be(decision.OwningTeamId, "one answer per parent");
    }

    [Theory(DisplayName = "036a must-fire: a stage run, the report StoredFile and a content row refuse with the same code when the team is unset")]
    [InlineData(FiledUnderTheBatch.StageRunAsItsWriterAsks)]
    [InlineData(FiledUnderTheBatch.ReportStoredFileAsItsWriterAsks)]
    [InlineData(FiledUnderTheBatch.ContentOfTheBatch)]
    public async Task EveryRowFiledUnderTheBatch_RefusesWhenTheTeamIsUnset(FiledUnderTheBatch shape)
    {
        TheApproverTeamExists();

        var answer = await Ask(Resolver(), QuestionFor(shape));

        answer.IsRefused.Should().BeTrue(answer.Reason);
        answer.RefusalCode.Should().Be(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved);
        answer.OwningTeamId.Should().BeNull("never the batch's business unit's team, never the creator");
    }

    // ── 2. Must fire: the team is missing (or cannot be used) ─────────────────────────────────────────────────────────────

    public enum Missing
    {
        NothingConfigured,
        NameWithoutBusinessUnit,
        MalformedId,
        NoSuchTeam,
        OnlyNearMissesCarryTheName,
        TeamIdOfAnAccessTeam,
    }

    [Theory(DisplayName = "036a must-fire: a missing or unusable approver team refuses, never another team")]
    [InlineData(Missing.NothingConfigured)]
    [InlineData(Missing.NameWithoutBusinessUnit)]
    [InlineData(Missing.MalformedId)]
    [InlineData(Missing.NoSuchTeam)]
    [InlineData(Missing.OnlyNearMissesCarryTheName)]
    [InlineData(Missing.TeamIdOfAnAccessTeam)]
    public async Task TheTeamIsMissing_Refuses(Missing cause)
    {
        switch (cause)
        {
            case Missing.NothingConfigured:
                TheApproverTeamExists();
                break;
            case Missing.NameWithoutBusinessUnit:
                TheApproverTeamExists();
                _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamNameKey] = ApproverTeamName;
                break;
            case Missing.MalformedId:
                TheApproverTeamExists();
                ConfigureByName();
                _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey] = "not-a-guid";
                break;
            case Missing.NoSuchTeam:
                ConfigureByName("No Such Team");
                TheApproverTeamExists();
                break;
            case Missing.OnlyNearMissesCarryTheName:
                ConfigureByName(); // the Access, Entra-group and default teams carry the name; no non-default Owner team does
                break;
            case Missing.TeamIdOfAnAccessTeam:
                var access = Guid.NewGuid();
                _directory.WithTeam(access, Directory.ChildBu, isDefault: false, teamType: 1, "Access approvers");
                _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey] = access.ToString();
                break;
        }

        var answer = await Ask(Resolver(), CreateQuestion(Approval()));

        answer.IsRefused.Should().BeTrue(answer.Reason);
        answer.RefusalCode.Should().Be(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved);
        answer.OwningTeamId.Should().BeNull("no fallback team");
    }

    // ── 3. Must fire: two teams have the name ─────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036a must-fire: two non-default Owner teams with the approver name in the unit refuse (ambiguous), never the first")]
    public async Task TwoTeamsHaveTheName_Refuses()
    {
        ConfigureByName();
        TheApproverTeamExists();
        _directory.WithTeam(SecondApproverTeam, Directory.ChildBu, isDefault: false, teamType: 0, ApproverTeamName.ToUpperInvariant());

        var answer = await Ask(Resolver(), CreateQuestion(Approval()));

        answer.IsRefused.Should().BeTrue(answer.Reason);
        answer.RefusalCode.Should().Be(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved);
        answer.Reason.Should().Contain(nameof(ConfiguredOwnerTeamStatus.Ambiguous));
    }

    // ── 3b. The customer's main business-unit subtree (uac-r2 ruling point 3) ─────────────────────────────────────────────

    public enum Placement
    {
        TheRootUnit,
        TheSecureRecordUnit,
    }

    [Theory(DisplayName = "036a must-fire: an approver team OUTSIDE the customer's main business-unit subtree refuses")]
    [InlineData(Placement.TheRootUnit)]
    [InlineData(Placement.TheSecureRecordUnit)]
    public async Task ATeamOutsideTheCustomerSubtree_Refuses(Placement placement)
    {
        var unit = placement == Placement.TheRootUnit ? Directory.GeneralBu : Directory.SecureBu;
        ConfigureByName(businessUnit: unit);
        TheApproverTeamExists(unit);

        var answer = await Ask(Resolver(), CreateQuestion(Approval()));

        answer.IsRefused.Should().BeTrue(answer.Reason);
        answer.RefusalCode.Should().Be(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved);
        answer.Reason.Should().Contain(nameof(ConfiguredOwnerTeamStatus.OutsideCustomerUnit));
        answer.OwningTeamId.Should().BeNull();
    }

    [Fact(DisplayName = "036a must-fire: an approver team configured BY ID outside the customer subtree refuses too (the id is no way around the check)")]
    public async Task ATeamOutsideTheCustomerSubtree_ById_Refuses()
    {
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey] = ApproverTeam.ToString();
        TheApproverTeamExists(Directory.SecureBu);

        var answer = await Ask(Resolver(), CreateQuestion(Approval()));

        answer.RefusalCode.Should().Be(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved, answer.Reason);
        answer.Reason.Should().Contain(nameof(ConfiguredOwnerTeamStatus.OutsideCustomerUnit));
    }

    public enum ApprovalRow
    {
        DecisionRecord,
        ReportStoredFile,
        StageRun,
    }

    [Theory(DisplayName = "036a must-fire: the customer unit configured AS the Secure Record unit, with the Secure Record Owners team as approver (by id), refuses")]
    [InlineData(ApprovalRow.DecisionRecord)]
    [InlineData(ApprovalRow.ReportStoredFile)]
    [InlineData(ApprovalRow.StageRun)]
    public async Task TheCustomerUnitIsTheSecureRecordUnit_Refuses(ApprovalRow row)
    {
        // The team and the customer unit share one top unit (SecureBu, a direct child of the root), so the subtree comparison alone
        // would admit it; the Secure Record unit is never a customer's unit.
        _directory.CustomerBusinessUnitSetting = Directory.SecureBu.ToString();
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey] = Directory.SecureNamedTeam.ToString();

        var question = row switch
        {
            ApprovalRow.DecisionRecord => CreateQuestion(Approval()),
            ApprovalRow.ReportStoredFile => QuestionFor(FiledUnderTheBatch.ReportStoredFileAsItsWriterAsks),
            _ => QuestionFor(FiledUnderTheBatch.StageRunAsItsWriterAsks),
        };
        var answer = await Ask(Resolver(), question);

        answer.IsRefused.Should().BeTrue(answer.Reason);
        answer.RefusalCode.Should().Be(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved);
        answer.Reason.Should().Contain(nameof(ConfiguredOwnerTeamStatus.OutsideCustomerUnit));
        answer.OwningTeamId.Should().BeNull("never the Secure Record Owners team for a row filed under a batch");
    }

    [Fact(DisplayName = "036a must-not-fire: with the customer unit set to the main unit, the Secure-unit check does not refuse an approver team there")]
    public async Task TheCustomerUnitIsNotTheSecureRecordUnit_ById_Resolves()
    {
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey] = ApproverTeam.ToString();
        TheApproverTeamExists();

        var answer = await Ask(Resolver(), QuestionFor(FiledUnderTheBatch.StageRunAsItsWriterAsks));

        answer.OwningTeamId.Should().Be(ApproverTeam, answer.Reason);
    }

    [Fact(DisplayName = "036a must-not-fire: an approver team in a unit BELOW the customer's main unit (Litigation) owns the record")]
    public async Task ATeamBelowTheCustomerUnit_Resolves()
    {
        ConfigureByName(businessUnit: Directory.CustomerChildBu);
        TheApproverTeamExists(Directory.CustomerChildBu);

        var answer = await Ask(Resolver(), CreateQuestion(Approval()));

        answer.OwningTeamId.Should().Be(ApproverTeam, answer.Reason);
    }

    [Fact(DisplayName = "036a must-not-fire: the customer setting naming a unit BELOW the main unit still admits a team in the main unit")]
    public async Task TheCustomerSettingBelowTheMainUnit_StillAdmitsTheMainUnit()
    {
        _directory.CustomerBusinessUnitSetting = Directory.CustomerChildBu.ToString();
        ConfigureByName();
        TheApproverTeamExists();

        var answer = await Ask(Resolver(), CreateQuestion(Approval()));

        answer.OwningTeamId.Should().Be(ApproverTeam, answer.Reason);
    }

    [Theory(DisplayName = "036a must-fire: the customer's unit unset or malformed refuses (the subtree cannot be decided), never 'no check'")]
    [InlineData(null)]
    [InlineData("not-a-guid")]
    public async Task TheCustomerUnitIsUnknown_Refuses(string? setting)
    {
        _directory.CustomerBusinessUnitSetting = setting;
        ConfigureByName();
        TheApproverTeamExists();

        var answer = await Ask(Resolver(), CreateQuestion(Approval()));

        answer.RefusalCode.Should().Be(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved, answer.Reason);
        answer.Reason.Should().Contain(nameof(ConfiguredOwnerTeamStatus.CustomerUnitUnresolved));
    }

    // ── 4. Must fire: a secure parent is present ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036a must-fire: a SECURE parent wins over the approver team (secure-if-any)")]
    public async Task ASecureParentIsPresent_TheSecureAnswerStands()
    {
        ConfigureByName();
        TheApproverTeamExists();
        CustomerContactOwnerTests.WithTheInvoices(_directory);

        var answer = await Ask(Resolver(), CreateQuestion(Approval(new DecisionRecordRef("sprk_invoice", CustomerContactOwnerTests.SecureInvoice))));

        answer.IsSecureOwner.Should().BeTrue(answer.Reason);
        answer.OwningTeamId.Should().Be(Directory.SecureNamedTeam);
        answer.OwningTeamId.Should().NotBe(ApproverTeam, "the approver-team rule never takes a record out of a secure record's isolation");
    }

    public enum SecureMatterAs
    {
        Core,
        ResolvedSignalSubject,
    }

    [Theory(DisplayName = "036a must-fire: a Decision Record under a batch AND a secure matter goes to the Secure team (secure-if-any)")]
    [InlineData(SecureMatterAs.Core)]
    [InlineData(SecureMatterAs.ResolvedSignalSubject)]
    public async Task UnderABatchAndASecureMatter_TheSecureTeamOwnsIt(SecureMatterAs how)
    {
        ConfigureByName();
        TheApproverTeamExists();
        var matter = Guid.NewGuid();
        _directory.WithSecureRoot("sprk_matter", matter);
        var request = how == SecureMatterAs.Core
            ? Approval() with { Core = new DecisionRecordCore("sprk_matter", matter, Guid.NewGuid()) }
            : Approval(new DecisionRecordRef("sprk_matter", matter));

        var answer = await Ask(Resolver(), CreateQuestion(request));

        answer.IsSecureOwner.Should().BeTrue(answer.Reason);
        answer.OwningTeamId.Should().Be(Directory.SecureNamedTeam);
    }

    [Fact(DisplayName = "036a: an import batch is a non-secure core like the service request — an ownership parent, never a reparentable child")]
    public void AnImportBatch_IsNotAReparentableChild()
    {
        RecordOwnershipResolver.IsOwnershipParent(ImportBatch).Should().BeTrue();
        RecordOwnershipResolver.IsReparentableChild(ImportBatch).Should().BeFalse();
        RecordOwnershipResolver.NonSecureCoreRoots.Should().Contain([ImportBatch, "sprk_servicerequest"]);
    }

    [Fact(DisplayName = "036a must-fire: a secure parent wins even when the approver team is unset (no refusal masks isolation)")]
    public async Task ASecureParentIsPresent_WithNoApproverTeam_StillSecure()
    {
        CustomerContactOwnerTests.WithTheInvoices(_directory);

        var answer = await Ask(Resolver(), CreateQuestion(Approval(new DecisionRecordRef("sprk_invoice", CustomerContactOwnerTests.SecureInvoice))));

        answer.IsSecureOwner.Should().BeTrue(answer.Reason);
    }

    [Fact(DisplayName = "036a must-fire: a batch that cannot be read refuses (parent unresolved), never the approver team")]
    public async Task TheBatchCannotBeRead_Refuses()
    {
        ConfigureByName();
        TheApproverTeamExists();
        var request = Approval() with { ItemSubject = new DecisionRecordRef(ImportBatch, Guid.NewGuid()) };

        var answer = await Ask(Resolver(), CreateQuestion(request));

        answer.RefusalCode.Should().Be(RecordOwnerRefusal.ParentUnresolved, answer.Reason);
    }

    // ── 5. Parity: the existing-row answer equals the create answer ───────────────────────────────────────────────────────

    /// <summary>The Decision Record as its writer files it (TodoRegardingBuilder): the import batch subject lookup and the pair id; no core.</summary>
    private static Entity TheWrittenRecord() => new("sprk_decisionrecord", Guid.NewGuid())
    {
        ["sprk_regardingimportbatch"] = new EntityReference(ImportBatch, Batch),
        ["sprk_regardingrecordid"] = Batch.ToString("D"),
        ["sprk_regardingrecordname"] = string.Empty,
    };

    private static Task<ExistingRowOwnership> ExistingRowQuestion(Entity row)
    {
        // A Decision Record with no sprk_steps reads nothing for its Signals (its question is Incomplete, decided over what is known).
        var noReads = new Mock<IGenericEntityService>(MockBehavior.Strict);
        return RecordOwnershipContext.ForExistingRowAsync(row, new ExistingRowReads(noReads.Object, null, null), CancellationToken.None);
    }

    public enum World
    {
        TeamResolves,
        TeamMissing,
        TwoTeams,
        OutsideTheCustomerSubtree,
    }

    [Theory(DisplayName = "036a parity: the existing-row question (ForExistingRowAsync) gets the create question's answer, resolved or refused")]
    [InlineData(World.TeamResolves)]
    [InlineData(World.TeamMissing)]
    [InlineData(World.TwoTeams)]
    [InlineData(World.OutsideTheCustomerSubtree)]
    public async Task TheExistingRowAnswer_EqualsTheCreateAnswer(World world)
    {
        switch (world)
        {
            case World.TeamResolves:
                ConfigureByName();
                TheApproverTeamExists();
                break;
            case World.TwoTeams:
                ConfigureByName();
                TheApproverTeamExists();
                _directory.WithTeam(SecondApproverTeam, Directory.ChildBu, isDefault: false, teamType: 0, ApproverTeamName);
                break;
            case World.OutsideTheCustomerSubtree:
                ConfigureByName(businessUnit: Directory.SecureBu);
                TheApproverTeamExists(Directory.SecureBu);
                break;
        }

        var resolver = Resolver();
        var create = CreateQuestion(Approval());
        var existing = await ExistingRowQuestion(TheWrittenRecord());

        existing.Undetermined.Should().BeNull();
        existing.NoCoreOwnerRule.Should().BeNull("the approver-team rule is the resolver's, applied on both paths, not a reported-only rule");
        existing.Context.Parents.Should().Equal(create.Parents);
        existing.Context.Parents.Should().Equal(new RecordOwnershipParent(ImportBatch, Batch));

        // The create names the approver as the person who asked; a reconcile names nobody. Compare the owner decision.
        var createAnswer = await Ask(resolver, create with { RequestedBy = null });
        var existingAnswer = await Ask(resolver, existing.Context);

        existingAnswer.Should().BeEquivalentTo(createAnswer);
        if (world == World.TeamResolves)
            existingAnswer.OwningTeamId.Should().Be(ApproverTeam);
        else
            existingAnswer.RefusalCode.Should().Be(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved);
    }

    // ── 6. A landed row's batch lookup is a citation, never a filing (uac-r2 gate review) ─────────────────────────────────
    //
    // BulkRecordWriter stamps sprk_importbatch on every row of every landing table. The batch is an ownership parent ONLY for its
    // approval Decision Record (sprk_regardingimportbatch), its stage runs and its report StoredFile (sprk_importbatch on each). On
    // every other table the stamp must leave the owner answer exactly as it is without the stamp.

    /// <summary>A landed row as BulkRecordWriter writes it: the batch stamp and nothing else that files it.</summary>
    private static Entity Landed(string table, bool withBatch = true)
    {
        var row = new Entity(table, Guid.NewGuid());
        if (withBatch)
            row["sprk_importbatch"] = new EntityReference(ImportBatch, Batch);
        return row;
    }

    [Theory(DisplayName = "036a must-fire: a landed row stamped with its batch keeps the answer it has without the stamp (never the approver team)")]
    [InlineData("sprk_document")]
    [InlineData("sprk_communication")]
    [InlineData("sprk_event")]
    public async Task ALandedRow_TheBatchStampDoesNotDecideItsOwner(string table)
    {
        ConfigureByName();
        TheApproverTeamExists();
        var resolver = Resolver();

        var stamped = RecordOwnershipContext.ForChild(Landed(table)) with { CallerSystemUserId = Directory.CallerUserId };
        var unstamped = RecordOwnershipContext.ForChild(Landed(table, withBatch: false)) with { CallerSystemUserId = Directory.CallerUserId };
        var answer = await Ask(resolver, stamped);
        var control = await Ask(resolver, unstamped);

        stamped.Parents.Should().BeEmpty("the batch stamp files the row under nothing");
        answer.OwningTeamId.Should().NotBe(ApproverTeam, answer.Reason);
        answer.Should().BeEquivalentTo(control, "the stamp changes nothing in the owner answer");
    }

    [Fact(DisplayName = "036a must-fire: a landed contact stamped with its batch is owned as any contact, not refused when the approver team is unset")]
    public async Task ALandedContact_IsTheCustomerTeams_EvenWithNoApproverTeam()
    {
        // No approver team is configured: before the fix the stamp made the batch the contact's parent and every landed contact was refused.
        var store = new Sprk.Bff.Api.Tests.AccessControl.IdentityBinding.InMemoryContactIdentityStore();
        store.DefaultTeams[CustomerContactOwnerTests.CustomerBu] = [CustomerContactOwnerTests.CustomerTeam];
        var resolver = _directory.Resolver(customerContactOwner:
            Sprk.Bff.Api.Tests.AccessControl.IdentityBinding.IdentityBindingTestKit.OwnerAwareBinder(store, CustomerContactOwnerTests.CustomerBu));

        var answer = await Ask(resolver, RecordOwnershipContext.ForChild(Landed("contact")));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.OwningTeamId.Should().Be(CustomerContactOwnerTests.CustomerTeam);
    }

    [Fact(DisplayName = "036a must-fire: the reconciler's question about a landed document names no parent (the batch stamp is a citation)")]
    public async Task ALandedDocument_TheExistingRowQuestion_NamesNoParent()
    {
        ConfigureByName();
        TheApproverTeamExists();

        var existing = await ExistingRowQuestion(Landed("sprk_document"));
        var answer = await Ask(Resolver(), existing.Context with { CallerSystemUserId = Directory.CallerUserId });

        existing.Context.Parents.Should().BeEmpty();
        answer.OwningTeamId.Should().NotBe(ApproverTeam, answer.Reason);
    }

    [Fact(DisplayName = "036a must-fire: setting or clearing a landed document's batch stamp is no re-file (it moves no parent)")]
    public void ALandedDocument_TheBatchStampIsNoParentOfAReFile()
    {
        RecordOwnershipResolver.OwnershipParentColumnsOf(Landed("sprk_document")).Should().BeEmpty();
        RecordReparent.ParentChangesWithClearsIn("sprk_document", new Dictionary<string, object?>
        {
            ["sprk_importbatch"] = new EntityReference(ImportBatch, Batch),
        }).Should().BeEmpty();
    }

    [Fact(DisplayName = "036a must-fire: a question that names the batch as a parent of any other table drops it (the table-level fence)")]
    public async Task AQuestionNamingTheBatchForAnotherTable_DropsIt()
    {
        ConfigureByName();
        TheApproverTeamExists();
        var resolver = Resolver();

        var batchOnly = RecordOwnershipContext.ForParents([new RecordOwnershipParent(ImportBatch, Batch)], callerSystemUserId: Directory.CallerUserId);
        var forDocument = batchOnly with { ChildEntityLogicalName = "sprk_document" };
        var forStageRun = batchOnly with { ChildEntityLogicalName = "sprk_processingjob" };
        // The answer the document's question gets with no batch parent at all (the pre-036a answer): the batch changes nothing.
        var noParent = RecordOwnershipContext.ForParents([], callerSystemUserId: Directory.CallerUserId)
            with
        { ChildEntityLogicalName = "sprk_document" };

        var withBatch = await Ask(resolver, forDocument);
        var withoutBatch = await Ask(resolver, noParent);
        withoutBatch.IsRefused.Should().BeFalse("control: an unfiled document gets an owner");
        (withBatch.IsRefused, withBatch.RefusalCode, withBatch.OwningTeamId, withBatch.IsSecureOwner)
            .Should().Be((withoutBatch.IsRefused, withoutBatch.RefusalCode, withoutBatch.OwningTeamId, withoutBatch.IsSecureOwner));
        withBatch.OwningTeamId.Should().NotBe(ApproverTeam);
        (await Ask(resolver, forStageRun)).OwningTeamId.Should().Be(ApproverTeam, "a stage run is filed under its batch");
    }

    [Theory(DisplayName = "036a: a lookup to a batch files a row only on the three filing pairs (case-insensitive)")]
    [InlineData("sprk_decisionrecord", "sprk_regardingimportbatch", true)]
    [InlineData("sprk_processingjob", "sprk_importbatch", true)]
    [InlineData("sprk_storedfile", "sprk_importbatch", true)]
    [InlineData("SPRK_StoredFile", "SPRK_ImportBatch", true)]
    [InlineData("sprk_document", "sprk_importbatch", false)]
    [InlineData("contact", "sprk_importbatch", false)]
    [InlineData("sprk_decisionrecord", "sprk_importbatch", false)]
    [InlineData("sprk_processingjob", "sprk_regardingimportbatch", false)]
    [InlineData(null, "sprk_importbatch", false)]
    public void TheBatchFilesOnlyOnTheThreePairs(string? table, string column, bool files)
    {
        RecordOwnershipResolver.IsCitation(table, column, ImportBatch).Should().Be(!files);
        // A lookup to any other table is unchanged by the batch rule.
        RecordOwnershipResolver.IsCitation(table, column, "sprk_matter").Should().BeFalse();
    }

    // ── 7. The approver team is never in or below the Secure Record unit (uac-r2 gate review) ─────────────────────────────

    private static readonly Guid NestedSecureBu = Guid.Parse("0036a000-0000-4000-8000-0000000000e1");
    private static readonly Guid BelowNestedSecureBu = Guid.Parse("0036a000-0000-4000-8000-0000000000e2");
    private const string NestedSecureBuName = "Nested Secure Record";

    /// <summary>
    /// The resolution itself, over this directory, with the Secure Record unit named <paramref name="secureUnitName"/>: a unit placed
    /// INSIDE the customer's main subtree (below <see cref="Directory.ChildBu"/>), so the top-unit comparison alone cannot see it.
    /// </summary>
    private Task<ConfiguredOwnerTeamResolution> ResolveApproverAsync(string secureUnitName)
    {
        _directory
            .WithBusinessUnit(NestedSecureBu, NestedSecureBuName, parent: Directory.ChildBu)
            .WithBusinessUnit(BelowNestedSecureBu, "Below nested secure", parent: NestedSecureBu);
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((Microsoft.Xrm.Sdk.Query.QueryExpression query, CancellationToken _) => Task.FromResult(_directory.Answer(query)));
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SecureRecord:BusinessUnitName"] = secureUnitName })
            .Build();
        return ConfiguredOwnerTeam.ResolveInCustomerUnitAsync(
            entities.Object, configuration, new ConfiguredOwnerTeamReference(ApproverTeam, null, null), Directory.ChildBu, CancellationToken.None);
    }

    public enum ApproverUnit
    {
        TheSecureRecordUnit,
        BelowTheSecureRecordUnit,
    }

    [Theory(DisplayName = "036a must-fire: an approver team in the Secure Record unit, or in a unit below it, is refused")]
    [InlineData(ApproverUnit.TheSecureRecordUnit)]
    [InlineData(ApproverUnit.BelowTheSecureRecordUnit)]
    public async Task AnApproverTeamInOrBelowTheSecureRecordUnit_IsRefused(ApproverUnit unit)
    {
        TheApproverTeamExists(unit == ApproverUnit.TheSecureRecordUnit ? NestedSecureBu : BelowNestedSecureBu);

        var team = await ResolveApproverAsync(NestedSecureBuName);

        team.IsResolved.Should().BeFalse(team.Reason);
        team.Status.Should().Be(ConfiguredOwnerTeamStatus.OutsideCustomerUnit);
        team.TeamId.Should().BeNull();
    }

    [Fact(DisplayName = "036a must-fire: a Secure Record unit name that matches no unit refuses, never 'nothing is secure'")]
    public async Task TheSecureRecordUnitCannotBeResolved_IsRefused()
    {
        TheApproverTeamExists();

        var team = await ResolveApproverAsync("No Such Secure Unit");

        team.IsResolved.Should().BeFalse(team.Reason);
        team.Status.Should().Be(ConfiguredOwnerTeamStatus.CustomerUnitUnresolved);
    }

    [Fact(DisplayName = "036a must-not-fire: an approver team in the customer's unit, outside the Secure Record unit, resolves")]
    public async Task AnApproverTeamOutsideTheSecureRecordUnit_Resolves()
    {
        TheApproverTeamExists();

        var team = await ResolveApproverAsync(NestedSecureBuName);

        team.IsResolved.Should().BeTrue(team.Reason);
        team.TeamId.Should().Be(ApproverTeam);
    }

    // ── 7. The batch row itself (task 048, owner D-ON-24): the approver team, by id only ─────────────────────────────────

    /// <summary>A new batch row as OnboardingBatchCreateService asks about it: its own fields, no lookup that files it.</summary>
    private static RecordOwnershipContext NewBatchRow() =>
        RecordOwnershipContext.ForChild(new Entity(ImportBatch, Guid.NewGuid())
        {
            ["sprk_name"] = "acme main load",
            ["sprk_customerid"] = "acme",
            ["sprk_batchkind"] = new OptionSetValue(100000001),
        }) with
        { CallerSystemUserId = Directory.CallerUserId };

    [Fact(DisplayName = "048 must-not-fire: a new import batch row is owned by the approver team configured by id")]
    public async Task ANewBatchRow_IsTheApproverTeams_ById()
    {
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey] = ApproverTeam.ToString();
        TheApproverTeamExists();

        var context = NewBatchRow();
        var answer = await Ask(Resolver(), context);

        context.Parents.Should().BeEmpty("a batch is filed under nothing");
        answer.IsOwned.Should().BeTrue(answer.Reason);
        answer.OwningTeamId.Should().Be(ApproverTeam);
        answer.IsSecureOwner.Should().BeFalse();
        answer.OwningTeamId.Should().NotBe(Directory.ChildTeam, "never the caller's business-unit team");
    }

    [Fact(DisplayName = "048 must-fire: a batch row with the approver team configured by NAME only refuses (K-a), never the caller's unit team")]
    public async Task ANewBatchRow_ByNameOnly_Refuses()
    {
        ConfigureByName();
        TheApproverTeamExists();

        var answer = await Ask(Resolver(), NewBatchRow());

        answer.RefusalCode.Should().Be(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved, answer.Reason);
        answer.OwningTeamId.Should().BeNull();
    }

    [Fact(DisplayName = "048 must-fire: a batch row with no approver team configured refuses; the business-unit fallback is never reached")]
    public async Task ANewBatchRow_Unconfigured_Refuses()
    {
        var answer = await Ask(Resolver(), NewBatchRow());

        answer.RefusalCode.Should().Be(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved, answer.Reason);
        answer.OwningTeamId.Should().NotBe(Directory.ChildTeam);
    }

    [Fact(DisplayName = "048 must-fire: an approver team configured by id outside the customer subtree refuses the batch row too")]
    public async Task ANewBatchRow_TeamOutsideTheCustomer_Refuses()
    {
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey] = ApproverTeam.ToString();
        TheApproverTeamExists(Directory.SecureBu);

        var answer = await Ask(Resolver(), NewBatchRow());

        answer.RefusalCode.Should().Be(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved, answer.Reason);
    }
}
