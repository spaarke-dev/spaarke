// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `contract`
//   - Path:     `tests/integration/contract/Api/Office/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155b-1 — the one proof that the shared Office host (OfficeVersionSaveTestWebAppFactory over
//     OfficeVersionSaveWorld) can ANSWER the create-time filing decision (EmailDocumentFilingMirror.CreateFiling) that task 155b-2 makes the
//     Office email save run for every save that identifies a C: C read app-only, the access walk's parents, the caller-rights probe. The
//     tests exist so 155b-2 can rely on the host; the behaviour they cover is pinned by EmailDocumentFilingCreatePathTests (158) and by
//     155b-2's own save tests. Out of scope for the project-close test diet beyond that: delete them with the seeding API if 155b-2 drops it.

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Xunit;
using static Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror;

namespace Sprk.Bff.Api.Tests.Api.Office;

/// <summary>
/// The shared Office host answers the create-time filing decision's reads (task 155b-1): C app-only, the access walk's parents and the
/// caller's rights per record. Every default is the host as it was; each seed is observed through the REAL helper
/// (<see cref="EmailDocumentFilingMirror.CreateFiling"/> over the host's real mirror, restamper and resolver).
/// </summary>
public sealed class OfficeHostEmailFilingDecisionSmokeTests
{
    private const int Standard = 100000000;
    private const int Restricted = 100000002;

    private static readonly Guid CommunicationId = Guid.Parse("155b1000-0000-4000-8000-000000000c01");
    private static readonly Guid FiledMatter = Guid.Parse("155b1000-0000-4000-8000-000000000a01");
    private static readonly Guid PickMatter = Guid.Parse("155b1000-0000-4000-8000-000000000a02");

    /// <summary>The probe .eml as the save will build it: an archive of C, no filing link.</summary>
    private static Entity ProbeEml() => new("sprk_document", Guid.NewGuid())
    {
        ["sprk_isemailarchive"] = true,
        ["sprk_relatedcommunication"] = new EntityReference("sprk_communication", CommunicationId),
        ["sprk_filename"] = "message.eml",
    };

    /// <summary>The staged row the access-only decision is asked about: the pane's pick plus C.</summary>
    private static Entity StagedRow() => new("sprk_document", Guid.NewGuid())
    {
        ["sprk_matter"] = new EntityReference("sprk_matter", PickMatter),
        ["sprk_relatedcommunication"] = new EntityReference("sprk_communication", CommunicationId),
    };

    private static async Task<(CreateFiling Filing, Entity Communication)> HelperAndCAsync(
        OfficeVersionSaveTestWebAppFactory factory, IServiceScope scope)
    {
        _ = factory.Services; // the host is built
        var mirror = scope.ServiceProvider.GetRequiredService<EmailDocumentFilingMirror>();
        var communication = await mirror.ReadCurrentAsync(CommunicationId, CancellationToken.None);
        return (mirror.AtCreate, communication);
    }

    [Fact]
    public async Task TheDefaultC_AnUnfiledEmailWithNoStatus_IsReadAppOnly_AndThePlanIsNotYetConfirmed_NotAFault()
    {
        var world = new OfficeVersionSaveWorld();
        using var factory = new OfficeVersionSaveTestWebAppFactory(world);
        using var scope = factory.Services.CreateScope();
        var (filing, communication) = await HelperAndCAsync(factory, scope);

        var plan = await filing.PlanAsync(ProbeEml(), CommunicationId, communication, null, CancellationToken.None);

        plan.Outcome.Should().Be(CreateFilingOutcome.NotConfirmed);
        plan.AwaitsConfirm.Should().BeTrue("an email C that is not Resolved: NotYetConfirmed, never an undecided plan");
        plan.ReasonCode.Should().BeNull("no fault");
        plan.Columns.Should().BeEmpty("nothing of C's filing is written for a C that is not Resolved");
    }

    [Fact]
    public async Task TheAccessOnlyDecision_OverAPickAndC_IsDecided_Standard_ByDefault()
    {
        var world = new OfficeVersionSaveWorld();
        using var factory = new OfficeVersionSaveTestWebAppFactory(world);
        using var scope = factory.Services.CreateScope();
        var (filing, _) = await HelperAndCAsync(factory, scope);

        var access = await filing.DecideAccessOnlyAsync(StagedRow(), CommunicationId, CancellationToken.None);

        access.IsDecided.Should().BeTrue("the walk read the pick and C, and both answered");
        (access.Permission ?? Standard).Should().Be(Standard, "no parent holds anything but Standard");
    }

    [Fact]
    public async Task ASeededResolvedC_FiledToMatterX_IsPlannedFiled_WithXInTheColumns()
    {
        var world = new OfficeVersionSaveWorld();
        world.EmailFiling.SeedCommunication(
            CommunicationId,
            associationStatus: AssociationStatusCodes.Resolved,
            primary: new EntityReference("sprk_matter", FiledMatter));
        using var factory = new OfficeVersionSaveTestWebAppFactory(world);
        using var scope = factory.Services.CreateScope();
        var (filing, communication) = await HelperAndCAsync(factory, scope);

        var plan = await filing.PlanAsync(ProbeEml(), CommunicationId, communication, null, CancellationToken.None);

        plan.Outcome.Should().Be(CreateFilingOutcome.Filed, plan.ReasonCode);
        plan.Columns["sprk_matter"].Should().Be(new EntityReference("sprk_matter", FiledMatter), "C's primary, in the direct lookup");
        plan.Owner.Should().NotBeNull();
    }

    [Fact]
    public async Task ASeededParentAccess_AndAParentReadFault_ReachTheDecision()
    {
        var world = new OfficeVersionSaveWorld();
        world.EmailFiling.SeedParentAccess("sprk_matter", PickMatter, Restricted);
        using var factory = new OfficeVersionSaveTestWebAppFactory(world);
        using var scope = factory.Services.CreateScope();
        var (filing, _) = await HelperAndCAsync(factory, scope);

        var restricted = await filing.DecideAccessOnlyAsync(StagedRow(), CommunicationId, CancellationToken.None);
        restricted.IsDecided.Should().BeTrue();
        restricted.Permission.Should().Be(Restricted, "the pick is Restricted, so the new document is");

        world.EmailFiling.FaultParentRead("sprk_matter", PickMatter);
        var faulted = await filing.DecideAccessOnlyAsync(StagedRow(), CommunicationId, CancellationToken.None);
        faulted.IsDecided.Should().BeFalse("a parent that cannot be read decides nothing: fail closed");
        faulted.ReasonCode.Should().Be(CreateFiling.AccessUndecided);
    }

    [Fact]
    public async Task TheCallerRightsProbe_AnswersFullRightsByDefault_AndTheSeededAnswerPerRecord()
    {
        var world = new OfficeVersionSaveWorld();
        var readOnly = DataverseAccessRightsMapper.FromAccessRightsString("ReadAccess");
        world.EmailFiling.SetCallerRights(PickMatter, readOnly);
        world.EmailFiling.SetCallerRights(FiledMatter, null);
        using var factory = new OfficeVersionSaveTestWebAppFactory(world);
        using var scope = factory.Services.CreateScope();
        _ = factory.Services;
        var probe = scope.ServiceProvider.GetRequiredService<CallerRecordAccessProbe>();
        var other = Guid.NewGuid();

        var answers = await probe.GetCallerRightsForRecordsOrUnknownAsync(
            "token", [("sprk_matters", PickMatter), ("sprk_matters", FiledMatter), ("sprk_matters", other)], CancellationToken.None);

        answers[0].Should().Be(readOnly, "seeded: read only");
        answers[1].Should().BeNull("seeded: unknown");
        answers[2].Should().Be(OfficeEmailFilingFacts.DefaultCallerRights, "nothing set: the host's full rights, as before");
        OfficeEmailFilingFacts.DefaultCallerRights.HasFlag(AccessRights.Read | AccessRights.Write | AccessRights.AppendTo).Should().BeTrue();
    }
}
