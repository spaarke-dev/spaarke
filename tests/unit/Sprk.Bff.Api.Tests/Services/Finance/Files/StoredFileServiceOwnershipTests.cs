using System.Text;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Finance.Files;

/// <summary>
/// The owner of a stored file created through <see cref="StoredFileService"/>'s own create path (the caller upload and the app create;
/// uac-r2 Q2): <c>sprk_storedfile</c> is a hard-deny table (UAC 194b R4b-2), so an ordinary file is owned by the restricted-content
/// owner team and never by a business unit's default team, and a Secure parent's file by the Secure team. The REAL resolver answers,
/// over <see cref="OwnershipDirectory"/>.
/// </summary>
public sealed class StoredFileServiceOwnershipTests
{
    private static readonly byte[] Pdf = Encoding.UTF8.GetBytes("%PDF-1.7 test file");
    private static readonly Guid ParentId = Guid.Parse("1a000000-0000-4000-8000-0000000000f2");
    private static readonly Guid AppRequester = Guid.Parse("a9900000-0000-4000-8000-0000000000f2");
    private static readonly Guid AppRequesterOid = Guid.Parse("a9900000-0000-4000-8000-0000000000f3");

    /// <summary>Every default team of the standard directory: an ordinary stored file is owned by none of them.</summary>
    private static readonly Guid[] DefaultTeams =
    [
        OwnershipDirectory.GeneralTeam, OwnershipDirectory.ChildTeam, OwnershipDirectory.CustomerChildTeam, OwnershipDirectory.SecureDefaultTeam,
    ];

    public enum CreatePath { Upload, App }

    private static StoredFilePurpose PurposeOf(StoredFileParentKind kind) => kind switch
    {
        StoredFileParentKind.Invoice => StoredFilePurpose.InvoiceSupportingFile,
        StoredFileParentKind.ProcedureVersion => StoredFilePurpose.ProcedureSource,
        StoredFileParentKind.BillingExport => StoredFilePurpose.ExportFile,
        StoredFileParentKind.ImportBatch => StoredFilePurpose.ImportReport,
        StoredFileParentKind.RuleSet => StoredFilePurpose.RulesReleaseBundle,
        StoredFileParentKind.RuleSimulation => StoredFilePurpose.RulesSimulationReport,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>
    /// The standard directory with both acting users in a business unit below the customer's top unit, and the parent record in that
    /// unit too, owned by its default team (an ordinary parent), or in the Secure Record unit owned by the Secure team.
    /// </summary>
    private static OwnershipDirectory World(StoredFileParent parent, bool secureParent = false) =>
        OwnershipDirectory.Standard()
            .WithUser(StatedCaller.SystemUserId, Guid.Parse(Sprk.Bff.Api.Tests.Api.Finance.FinanceAuthzTestAuthHandler.CallerObjectId), OwnershipDirectory.CustomerChildBu)
            .WithUser(AppRequester, AppRequesterOid, OwnershipDirectory.CustomerChildBu)
            .WithRecord(
                parent.Table, parent.Id,
                secureParent ? OwnershipDirectory.SecureBu : OwnershipDirectory.CustomerChildBu,
                owningTeam: secureParent ? OwnershipDirectory.SecureNamedTeam : OwnershipDirectory.CustomerChildTeam);

    private static async Task<StoredFileCreateResult> CreateAsync(StoredFileRig rig, CreatePath path, StoredFileParent parent, Guid? requestedBy = null)
    {
        var purpose = PurposeOf(parent.Kind);
        if (path == CreatePath.Upload)
        {
            if (parent.Kind == StoredFileParentKind.ProcedureVersion)
            {
                rig.GrantVersion(parent.Id, Guid.NewGuid());
            }
            else
            {
                rig.Probe.Grant(parent.EntitySet, parent.Id, Spaarke.Dataverse.AccessRights.Write);
            }

            return await rig.Service.UploadForCallerAsync(
                StoredFileRig.Caller(), "token", purpose, parent, "a.pdf", "application/pdf", new MemoryStream(Pdf), CancellationToken.None);
        }

        var spec = new StoredFileRowSpec
        {
            FileId = Guid.NewGuid(),
            Purpose = purpose,
            Parent = parent,
            Name = "a.pdf",
            ContentType = "application/pdf",
        };
        return await rig.Service.CreateForAppAsync(spec, new MemoryStream(Pdf), requestedBy, CancellationToken.None);
    }

    private static Guid OwnerOf(StoredFileRig rig, StoredFileCreateResult result)
    {
        result.IsCreated.Should().BeTrue(result.RefusalCode);
        var owner = rig.Dataverse.Rows[result.FileId!.Value].GetAttributeValue<EntityReference>("ownerid");
        owner.Should().NotBeNull("the row is written with its resolved owner");
        owner.LogicalName.Should().Be("team");
        return owner.Id;
    }

    /// <summary>
    /// Every parent kind and path EXCEPT the import batch: spaarke-data-onboarding-r1 task 036a (uac-r2 ruling (B), 2026-12-08) made the
    /// batch the ownership parent of its own import-report file, answered by the configured batch approver team (the batch tests below).
    /// </summary>
    public static TheoryData<StoredFileParentKind, CreatePath> EveryParentKindAndPath()
    {
        var data = new TheoryData<StoredFileParentKind, CreatePath>();
        foreach (var kind in Enum.GetValues<StoredFileParentKind>().Where(k => k != StoredFileParentKind.ImportBatch))
        {
            data.Add(kind, CreatePath.Upload);
            data.Add(kind, CreatePath.App);
        }

        return data;
    }

    [Theory(DisplayName = "uac-r2 Q2 must-fire: an ordinary stored file, under every parent kind and on both create paths, is owned by the restricted-content owner team, never a business unit's default team")]
    [MemberData(nameof(EveryParentKindAndPath))]
    public async Task OrdinaryStoredFile_IsOwnedByTheRestrictedContentTeam(StoredFileParentKind kind, CreatePath path)
    {
        var parent = new StoredFileParent(kind, ParentId);
        var rig = new StoredFileRig { Ownership = World(parent) };

        var owner = OwnerOf(rig, await CreateAsync(rig, path, parent, requestedBy: AppRequester));

        owner.Should().Be(OwnershipDirectory.RestrictedContentTeam);
        DefaultTeams.Should().NotContain(owner);
        rig.Ownership!.IsTeamOfTheSecureRecordBusinessUnit(owner).Should().BeFalse();

        // The question is the written row's own: its table, and the parents ForChild reads off the row as written.
        var asked = rig.OwnerContexts.Should().ContainSingle().Subject;
        asked.ChildEntityLogicalName.Should().Be(StoredFileSchema.Entity);
        var written = RecordOwnershipContext.ForChild(rig.Dataverse.Rows[rig.Dataverse.Rows.Keys.Single()]);
        asked.Parents.Should().Equal(written.Parents);
        asked.SecureOnlyParents.Should().Equal(written.SecureOnlyParents);
    }

    [Theory(DisplayName = "uac-r2 Q2: a stored file under a Secure invoice is owned by the Secure Record owner team, on both create paths")]
    [InlineData(CreatePath.Upload)]
    [InlineData(CreatePath.App)]
    public async Task StoredFile_UnderASecureInvoice_IsOwnedByTheSecureTeam(CreatePath path)
    {
        var parent = new StoredFileParent(StoredFileParentKind.Invoice, ParentId);
        var rig = new StoredFileRig { Ownership = World(parent, secureParent: true) };

        var owner = OwnerOf(rig, await CreateAsync(rig, path, parent, requestedBy: AppRequester));

        owner.Should().Be(OwnershipDirectory.SecureNamedTeam);
        rig.Ownership!.IsTeamOfTheSecureRecordBusinessUnit(owner).Should().BeTrue();
        owner.Should().NotBe(OwnershipDirectory.RestrictedContentTeam);
    }

    [Theory(DisplayName = "uac-r2 Q2: a parent that files nothing (a billing export, a procedure version) leaves the file unfiled - the acting user's business unit decides, through the restricted-content team of that user's customer top unit")]
    [InlineData(StoredFileParentKind.BillingExport, CreatePath.Upload)]
    [InlineData(StoredFileParentKind.BillingExport, CreatePath.App)]
    [InlineData(StoredFileParentKind.ProcedureVersion, CreatePath.Upload)]
    [InlineData(StoredFileParentKind.ProcedureVersion, CreatePath.App)]
    public async Task NoCoreParent_FallsBackToTheActingUser_ThenTheRestrictedContentTeam(StoredFileParentKind kind, CreatePath path)
    {
        var parent = new StoredFileParent(kind, ParentId);
        // The parent sits in the Secure Record unit: it is not an ownership parent, so it is never read and decides nothing.
        var rig = new StoredFileRig { Ownership = World(parent, secureParent: true) };

        var owner = OwnerOf(rig, await CreateAsync(rig, path, parent, requestedBy: AppRequester));

        var asked = rig.OwnerContexts.Should().ContainSingle().Subject;
        asked.Parents.Should().BeEmpty("a billing export and a procedure version are not ownership parents");
        asked.CallerSystemUserId.Should().Be(path == CreatePath.Upload ? StatedCaller.SystemUserId : AppRequester);
        owner.Should().Be(OwnershipDirectory.RestrictedContentTeam);
        var answer = await rig.Ownership!.Resolver().ResolveOwnerAsync(asked, CancellationToken.None);
        answer.InPlaceOfDefaultTeamId.Should().Be(OwnershipDirectory.CustomerChildTeam, "the acting user's business-unit default team is what it replaces");
    }

    [Theory(DisplayName = "uac-r2 re-check K: under a parent that files nothing, a source document is the primary - its business unit decides, and a Secure source still gives the Secure team")]
    [InlineData(StoredFileParentKind.BillingExport, false)]
    [InlineData(StoredFileParentKind.BillingExport, true)]
    [InlineData(StoredFileParentKind.ProcedureVersion, false)]
    [InlineData(StoredFileParentKind.ProcedureVersion, true)]
    public async Task NoCoreParent_WithASourceDocument_TheDocumentIsThePrimary(StoredFileParentKind kind, bool secureDocument)
    {
        var parent = new StoredFileParent(kind, ParentId);
        var documentId = Guid.Parse("d0c00000-0000-4000-8000-0000000000f2");
        var directory = World(parent).WithRecord(
            StoredFileSchema.DocumentTable, documentId,
            secureDocument ? OwnershipDirectory.SecureBu : OwnershipDirectory.CustomerChildBu,
            owningTeam: secureDocument ? OwnershipDirectory.SecureNamedTeam : OwnershipDirectory.CustomerChildTeam);
        var rig = new StoredFileRig { Ownership = directory };
        var spec = new StoredFileRowSpec
        {
            FileId = Guid.NewGuid(),
            Purpose = PurposeOf(kind),
            Parent = parent,
            Name = "a.pdf",
            ContentType = "application/pdf",
            SourceDocumentId = documentId,
        };

        var owner = OwnerOf(rig, await rig.Service.CreateForAppAsync(spec, new MemoryStream(Pdf), AppRequester, CancellationToken.None));

        var asked = rig.OwnerContexts.Should().ContainSingle().Subject;
        asked.TargetEntityLogicalName.Should().Be(StoredFileSchema.DocumentTable, "the parent is filtered out, so the source document leads");
        asked.TargetRecordId.Should().Be(documentId);
        owner.Should().Be(secureDocument ? OwnershipDirectory.SecureNamedTeam : OwnershipDirectory.RestrictedContentTeam);
    }

    [Theory(DisplayName = "uac-r2 Q2 (fail closed): an app create under a parent that files nothing, with no acting user, is refused and writes nothing")]
    [InlineData(StoredFileParentKind.BillingExport)]
    [InlineData(StoredFileParentKind.ProcedureVersion)]
    public async Task NoCoreParent_NoActingUser_IsRefused(StoredFileParentKind kind)
    {
        var parent = new StoredFileParent(kind, ParentId);
        var rig = new StoredFileRig { Ownership = World(parent) };

        var result = await CreateAsync(rig, CreatePath.App, parent, requestedBy: null);

        result.RefusalCode.Should().Be(StoredFileRefusal.OwnerUnresolved);
        rig.Gateway.StorageCalls.Should().Be(0);
        rig.Dataverse.Writes.Should().Be(0);
    }

    // ── spaarke-data-onboarding-r1 task 036a (uac-r2 ruling (B), 2026-12-08): the import batch owns its import-report file ──────
    // The batch lookup routes through RecordOwnershipResolver's batch rule to the configured batch approver team, on both create paths
    // and on the existing-row question; a missing or ambiguous team refuses, with no fallback; a file with no batch lookup is unchanged.

    private static readonly Guid ApproverTeam = Guid.Parse("0036a000-0000-4000-8000-0000000000f1");
    private const string ApproverTeamName = "Onboarding Batch Approvers";

    public enum ApproverWorld { TeamResolves, NothingConfigured, NoSuchTeam, TwoTeams }

    /// <summary>
    /// <see cref="World"/> with the batch approver configuration: the customer's main unit (<see cref="OwnershipDirectory.ChildBu"/>,
    /// above the acting users' Litigation unit), and the approver team named in it, per <paramref name="world"/>.
    /// </summary>
    private static OwnershipDirectory ApproverDirectory(StoredFileParent parent, ApproverWorld world)
    {
        var directory = World(parent);
        directory.CustomerBusinessUnitSetting = OwnershipDirectory.ChildBu.ToString();
        if (world == ApproverWorld.NothingConfigured)
            return directory.WithTeam(ApproverTeam, OwnershipDirectory.ChildBu, isDefault: false, teamType: 0, ApproverTeamName);

        directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamNameKey] = ApproverTeamName;
        directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverBusinessUnitIdKey] = OwnershipDirectory.ChildBu.ToString();
        if (world != ApproverWorld.NoSuchTeam)
            directory.WithTeam(ApproverTeam, OwnershipDirectory.ChildBu, isDefault: false, teamType: 0, ApproverTeamName);
        if (world == ApproverWorld.TwoTeams)
            directory.WithTeam(Guid.NewGuid(), OwnershipDirectory.ChildBu, isDefault: false, teamType: 0, ApproverTeamName);
        return directory;
    }

    [Theory(DisplayName = "036a must-not-fire: the import-report file of a batch is owned by the configured approver team, on both create paths - never the restricted-content team or a default team")]
    [InlineData(CreatePath.Upload)]
    [InlineData(CreatePath.App)]
    public async Task ImportReport_IsOwnedByTheApproverTeam(CreatePath path)
    {
        var parent = new StoredFileParent(StoredFileParentKind.ImportBatch, ParentId);
        var rig = new StoredFileRig { Ownership = ApproverDirectory(parent, ApproverWorld.TeamResolves) };

        var owner = OwnerOf(rig, await CreateAsync(rig, path, parent, requestedBy: AppRequester));

        owner.Should().Be(ApproverTeam);
        owner.Should().NotBe(OwnershipDirectory.RestrictedContentTeam);
        DefaultTeams.Should().NotContain(owner);
        var asked = rig.OwnerContexts.Should().ContainSingle().Subject;
        asked.ChildEntityLogicalName.Should().Be(StoredFileSchema.Entity);
        asked.Parents.Should().Equal(new RecordOwnershipParent(StoredFileSchema.ImportBatchTable, ParentId));
    }

    [Fact(DisplayName = "036a must-not-fire: an app create of the import report with no acting user still gets the approver team (the batch answers, not the caller)")]
    public async Task ImportReport_NoActingUser_IsOwnedByTheApproverTeam()
    {
        var parent = new StoredFileParent(StoredFileParentKind.ImportBatch, ParentId);
        var rig = new StoredFileRig { Ownership = ApproverDirectory(parent, ApproverWorld.TeamResolves) };

        var owner = OwnerOf(rig, await CreateAsync(rig, CreatePath.App, parent, requestedBy: null));

        owner.Should().Be(ApproverTeam);
    }

    [Theory(DisplayName = "036a: an import report with a source document - the batch is the primary; an ordinary document leaves the approver team, a Secure one gives the Secure team (secure-if-any)")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImportReport_WithASourceDocument_TheBatchLeads_SecureIfAnyStillWins(bool secureDocument)
    {
        var parent = new StoredFileParent(StoredFileParentKind.ImportBatch, ParentId);
        var documentId = Guid.Parse("d0c00000-0000-4000-8000-0000000000f3");
        var directory = ApproverDirectory(parent, ApproverWorld.TeamResolves).WithRecord(
            StoredFileSchema.DocumentTable, documentId,
            secureDocument ? OwnershipDirectory.SecureBu : OwnershipDirectory.CustomerChildBu,
            owningTeam: secureDocument ? OwnershipDirectory.SecureNamedTeam : OwnershipDirectory.CustomerChildTeam);
        var rig = new StoredFileRig { Ownership = directory };
        var spec = new StoredFileRowSpec
        {
            FileId = Guid.NewGuid(),
            Purpose = StoredFilePurpose.ImportReport,
            Parent = parent,
            Name = "a.pdf",
            ContentType = "application/pdf",
            SourceDocumentId = documentId,
        };

        var owner = OwnerOf(rig, await rig.Service.CreateForAppAsync(spec, new MemoryStream(Pdf), AppRequester, CancellationToken.None));

        var asked = rig.OwnerContexts.Should().ContainSingle().Subject;
        asked.TargetEntityLogicalName.Should().Be(StoredFileSchema.ImportBatchTable);
        owner.Should().Be(secureDocument ? OwnershipDirectory.SecureNamedTeam : ApproverTeam);
    }

    [Theory(DisplayName = "036a must-fire: a missing or ambiguous approver team refuses the import-report create and writes nothing (no fallback team)")]
    [InlineData(ApproverWorld.NothingConfigured, CreatePath.Upload)]
    [InlineData(ApproverWorld.NothingConfigured, CreatePath.App)]
    [InlineData(ApproverWorld.NoSuchTeam, CreatePath.Upload)]
    [InlineData(ApproverWorld.NoSuchTeam, CreatePath.App)]
    [InlineData(ApproverWorld.TwoTeams, CreatePath.Upload)]
    [InlineData(ApproverWorld.TwoTeams, CreatePath.App)]
    public async Task ImportReport_TheApproverTeamCannotBeResolved_IsRefused(ApproverWorld world, CreatePath path)
    {
        var parent = new StoredFileParent(StoredFileParentKind.ImportBatch, ParentId);
        var rig = new StoredFileRig { Ownership = ApproverDirectory(parent, world) };

        var result = await CreateAsync(rig, path, parent, requestedBy: AppRequester);

        result.IsCreated.Should().BeFalse();
        result.RefusalCode.Should().Be(StoredFileRefusal.OwnerUnresolved);
        rig.Gateway.StorageCalls.Should().Be(0);
        rig.Dataverse.Writes.Should().Be(0);
        var answer = await rig.Ownership!.Resolver().ResolveOwnerAsync(rig.OwnerContexts.Single(), CancellationToken.None);
        answer.RefusalCode.Should().Be(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved, answer.Reason);
    }

    [Theory(DisplayName = "036a must-not-fire: a stored file with no batch lookup keeps its owner path, even with the approver team configured")]
    [InlineData(StoredFileParentKind.Invoice, CreatePath.Upload)]
    [InlineData(StoredFileParentKind.Invoice, CreatePath.App)]
    [InlineData(StoredFileParentKind.BillingExport, CreatePath.Upload)]
    [InlineData(StoredFileParentKind.BillingExport, CreatePath.App)]
    [InlineData(StoredFileParentKind.ProcedureVersion, CreatePath.Upload)]
    [InlineData(StoredFileParentKind.ProcedureVersion, CreatePath.App)]
    public async Task NoBatchLookup_KeepsTheRestrictedContentTeam_WithTheApproverTeamConfigured(StoredFileParentKind kind, CreatePath path)
    {
        var parent = new StoredFileParent(kind, ParentId);
        var rig = new StoredFileRig { Ownership = ApproverDirectory(parent, ApproverWorld.TeamResolves) };

        var owner = OwnerOf(rig, await CreateAsync(rig, path, parent, requestedBy: AppRequester));

        owner.Should().Be(OwnershipDirectory.RestrictedContentTeam);
        owner.Should().NotBe(ApproverTeam);
    }

    [Theory(DisplayName = "036a parity: the existing-row question (ForExistingRowAsync) about the written import report gets the create's answer, resolved or refused")]
    [InlineData(ApproverWorld.TeamResolves)]
    [InlineData(ApproverWorld.NoSuchTeam)]
    [InlineData(ApproverWorld.TwoTeams)]
    public async Task ImportReport_TheExistingRowAnswer_EqualsTheCreateAnswer(ApproverWorld world)
    {
        var parent = new StoredFileParent(StoredFileParentKind.ImportBatch, ParentId);
        var directory = ApproverDirectory(parent, world);
        // The row as BuildRow writes it: the batch lookup is the only lookup that files it.
        var row = new Entity(StoredFileSchema.Entity, Guid.NewGuid())
        {
            [StoredFileSchema.ImportBatchTable] = new EntityReference(StoredFileSchema.ImportBatchTable, ParentId),
        };
        var noReads = new Moq.Mock<Spaarke.Dataverse.IGenericEntityService>(Moq.MockBehavior.Strict);

        var existing = await RecordOwnershipContext.ForExistingRowAsync(row, new ExistingRowReads(noReads.Object, null, null), CancellationToken.None);
        var create = RecordOwnershipContext.ForChild(row);
        var resolver = directory.Resolver();
        var existingAnswer = await resolver.ResolveOwnerAsync(existing.Context, CancellationToken.None);
        var createAnswer = await resolver.ResolveOwnerAsync(create, CancellationToken.None);

        existing.Undetermined.Should().BeNull();
        existing.Context.Parents.Should().Equal(create.Parents);
        existingAnswer.Should().BeEquivalentTo(createAnswer);
        if (world == ApproverWorld.TeamResolves)
            existingAnswer.OwningTeamId.Should().Be(ApproverTeam);
        else
            existingAnswer.RefusalCode.Should().Be(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved);
    }
}
