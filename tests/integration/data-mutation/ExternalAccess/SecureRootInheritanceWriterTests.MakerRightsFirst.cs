using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureRootInheritanceTests;
using Harness = Sprk.Bff.Api.Tests.AccessControl.AssignedAccessTestDoubles.Harness;

namespace Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;

/// <summary>
/// Create-latency design 2026-12-07, item 4 (review F4): the maker-rights check on a SECURE create, driven through the REAL
/// isolated-create path (<c>POST /api/v1/child-records/sprk_project?secure=true</c>: the real gate, provisioning's fixture, the
/// real materializer). The project is created owned by the Secure Record Owners team (<see cref="SecureTeam"/>), and
/// <c>CompleteIsolatedCreateAsync</c> shares it to its creator BEFORE the "Assigned *" step. The maker is the creator, is NOT a
/// member of that team, and is the project's Assigned To (their own linked contact).
/// </summary>
/// <remarks>The rights read is answered from the shares actually written (provisioning's share table and the materializer's), plus
/// full rights only for a member of the owner team — this maker is none — so the answer is exactly what the creator share gives.
/// The same derivation, re-run after the create (<see cref="SecureMakerRun.RightsNow"/>), is what the maker holds when it returns.</remarks>
public partial class SecureRootInheritanceWriterTests
{
    /// <summary>The Dataverse share-mask bits and the rights they carry.</summary>
    private static readonly (string Name, AccessRights Right)[] ShareBits =
    [
        ("ReadAccess", AccessRights.Read), ("WriteAccess", AccessRights.Write), ("AppendAccess", AccessRights.Append),
        ("AppendToAccess", AccessRights.AppendTo), ("ShareAccess", AccessRights.Share), ("DeleteAccess", AccessRights.Delete),
    ];

    private static AccessRights RightsOfMask(int mask) =>
        ShareBits.Where(b => (mask & RecordShareLevels.MaskForRightsCsv(b.Name)) != 0)
            .Aggregate(AccessRights.None, (rights, b) => rights | b.Right);

    /// <param name="RightsNow">A principal's rights on a record, derived from the share tables as they stand when called.</param>
    private sealed record SecureMakerRun(
        Guid Created, int InlinePasses, IReadOnlyList<(Guid Principal, string EntitySet, Guid Record)> RightsReads,
        AccessRights? Answered, IReadOnlyList<Sprk.Bff.Api.Services.Jobs.JobContract> Jobs, Harness Harness,
        Func<Guid, Guid, AccessRights> RightsNow);

    /// <summary>A secure-from-creation project whose Assigned To is its maker's (the creator's) own contact.</summary>
    /// <param name="beforeRightsRead">Runs as the "Assigned *" step reads the maker's rights (isolation already completed): a change
    /// made outside the BFF in between, which the read then sees.</param>
    private async Task<SecureMakerRun> CreateSecureProjectForItsMakerAsync(bool queueFails, Action<Guid>? beforeRightsRead = null)
    {
        var harness = new Harness { Participations = new(new RootRecordFlags(IsSecure: true, IsRestricted: false)) };
        harness.Contact(ProjectAssignee);
        // The maker's contact is linked to the maker (the creator), as Dataverse links a user's primary contact.
        harness.Store.UsersByLink.GetOrAdd(ProjectAssignee, _ => new List<AssignedLinkCandidate>())
            .Add(new AssignedLinkCandidate(Creator, ProjectAssignee, Guid.NewGuid(), false, 0, null, false));
        harness.Identities.AddSystemUser(Creator, Guid.NewGuid(), $"{Creator:N}@firm.example", primaryContactId: ProjectAssignee);

        var secureOwnerTeamMembers = new HashSet<Guid>(); // the maker is not a member of the Secure Record Owners team
        AccessRights RightsNow(Guid principal, Guid id) =>
            RightsOfMask(_fixture.ShareMaskOf(id, principal)
                | (harness.Shares.MaskOf("sprk_project", id, DataversePrincipalRef.User(principal)) ?? 0))
            | (secureOwnerTeamMembers.Contains(principal) ? RightsOfMask(RecordShareLevels.MaskForRightsCsv(RecordShareLevels.FullAccessRights)) : AccessRights.None);

        var reads = new List<(Guid, string, Guid)>();
        AccessRights? answered = null;
        var rights = new Mock<IDataverseRecordShareService>(MockBehavior.Strict);
        rights.Setup(s => s.GetPrincipalRightsOrUnknownAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid principal, string set, Guid id, CancellationToken _) =>
            {
                reads.Add((principal, set, id));
                beforeRightsRead?.Invoke(id);
                var held = RightsNow(principal, id);
                answered = held;
                return Task.FromResult<AccessRights?>(held);
            });

        var jobsQueued = new List<Sprk.Bff.Api.Services.Jobs.JobContract>();
        var jobs = new Mock<Sprk.Bff.Api.Services.Jobs.JobSubmissionService>(
            MockBehavior.Strict,
            Microsoft.Extensions.Options.Options.Create(new Sprk.Bff.Api.Configuration.ServiceBusOptions { QueueName = "sdap-jobs" }),
            Mock.Of<Microsoft.Extensions.Logging.ILogger<Sprk.Bff.Api.Services.Jobs.JobSubmissionService>>(),
            new Mock<Azure.Messaging.ServiceBus.ServiceBusClient>().Object);
        if (queueFails)
        {
            jobs.Setup(j => j.SubmitJobAsync(It.IsAny<Sprk.Bff.Api.Services.Jobs.JobContract>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new Azure.Messaging.ServiceBus.ServiceBusException(
                    "Simulated send failure.", Azure.Messaging.ServiceBus.ServiceBusFailureReason.ServiceCommunicationProblem));
        }
        else
        {
            jobs.Setup(j => j.SubmitJobAsync(It.IsAny<Sprk.Bff.Api.Services.Jobs.JobContract>(), It.IsAny<CancellationToken>()))
                .Callback<Sprk.Bff.Api.Services.Jobs.JobContract, CancellationToken>((job, _) => jobsQueued.Add(job))
                .Returns(Task.CompletedTask);
        }

        var inlinePasses = 0;
        var services = new ServiceCollection();
        services.AddScoped(_ =>
        {
            Interlocked.Increment(ref inlinePasses);
            return harness.Materializer;
        });
        services.AddSingleton(IdentityNormalizationFixtures.WithContact(ProjectAssignee).Object);
        services.AddSingleton(rights.Object);
        services.AddSingleton(jobs.Object);
        var appOnly = AppCreatesIntoTheWorld(afterCreate: id =>
        {
            harness.Store.Root(ExternalGrantRootType.Project, id);
            harness.Store.Assign(ExternalGrantRootType.Project, id, "sprk_assignedtointernal", ProjectAssignee);
        });

        var result = await CreateProjectThroughTheRoute(
            SecureCaller(), "true", appOnly.Object, services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());

        RouteStatus(result).Should().Be(StatusCodes.Status201Created, RouteDetail(result));
        var created = _writes.Should().ContainSingle().Subject.Id;
        if (beforeRightsRead is null) // otherwise the creator share was narrowed outside the BFF on purpose; that test asserts it
            ShouldBeSecure(created, "created into isolation and completed before the \"Assigned *\" step");
        return new SecureMakerRun(created, inlinePasses, reads, answered, jobsQueued, harness, RightsNow);
    }

    /// <summary>Runs a queued create-grant job over the run's materializer, as the queue would.</summary>
    private static async Task RunQueuedGrantAsync(SecureMakerRun run, Sprk.Bff.Api.Services.Jobs.JobContract job)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => run.Harness.Materializer);
        var handler = new Sprk.Bff.Api.Services.Jobs.Handlers.AssignedAccessCreateGrantJobHandler(
            services.BuildServiceProvider(), new Spaarke.Scheduling.ProcessLocalScheduledJobLease(),
            NullLogger<Sprk.Bff.Api.Services.Jobs.Handlers.AssignedAccessCreateGrantJobHandler>.Instance);
        var outcome = await handler.ProcessAsync(job, CancellationToken.None);
        outcome.Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Completed, outcome.ErrorMessage);
    }

    /// <summary>
    /// Must not fire (uac-r2 ruling on 4e, option a: a skip never grants and eligibility still decides). The pass was queued and the
    /// maker's rights, read after isolation completed, are exactly what the creator share gives (provisioning's creator rights are
    /// the Collaborate mask the "Assigned *" share would write), so the inline grant is skipped. The skip adds no share; the maker,
    /// not a member of the owner team, opens the row on the creator share alone; and the queued pass writes the Assigned row.
    /// </summary>
    [Fact]
    public async Task SecureFromCreation_ForItsMaker_TheCreatorShareGivesTheFullMask_SoTheInlineGrantIsSkipped_AndTheQueuedPassWritesTheRow()
    {
        var run = await CreateSecureProjectForItsMakerAsync(queueFails: false);

        run.RightsReads.Should().ContainSingle().Which.Should().Be((Creator, "sprk_projects", run.Created));
        _fixture.ShareMaskOf(run.Created, Creator).Should().Be(RecordShareLevels.MaskForRightsCsv(ProvisionProjectEndpoint.CreatorAccessRights),
            "the creator share was written before the \"Assigned *\" step");
        run.Answered.Should().Be(RightsOfMask(AssignedAccessMaterializer.CollaborateMask),
            "the maker holds exactly the creator share's rights: nothing from the Secure Record Owners team");
        run.InlinePasses.Should().Be(0, "the creator share already gives the full mask and the pass was queued");
        run.Harness.Store.RowsOf(run.Created, ProjectAssignee).Should().BeEmpty("nothing is written for the maker in the request");
        run.Harness.Shares.WriteLog.Should().BeEmpty("a skip never grants: no share is added in the request");
        run.RightsNow(Creator, run.Created).Should().HaveFlag(AccessRights.Read,
            "049b: at return the maker opens the row, on the creator share alone");

        await RunQueuedGrantAsync(run, run.Jobs.Should().ContainSingle("the full pass was submitted").Subject);

        run.Harness.Store.RowsOf(run.Created, ProjectAssignee).Should().ContainSingle("the queued pass writes the Assigned row")
            .Which.State.Should().Be(AssignedAccessState.PendingConfirmation, "Secure: the materializer suggests, as it always has");
        run.Harness.Shares.WriteLog.Should().NotContain(w => w.Principal == DataversePrincipalRef.User(Creator),
            "no extra share for the maker: Secure suggests, it does not share");
        _fixture.ShareMaskOf(run.Created, Creator).Should().Be(AssignedAccessMaterializer.CollaborateMask, "the creator share is unchanged");
    }

    /// <summary>
    /// The nearest faithful case of "the creator share lacks a right" on the real path. Provisioning always writes the creator share
    /// with exactly <see cref="ProvisionProjectEndpoint.CreatorAccessRights"/> (a constant, confirmed after the write), so the BFF cannot
    /// produce a narrower one; here the share is narrowed outside the BFF (Share removed) after isolation completed, as the
    /// "Assigned *" step reads the maker's rights. A right is missing, so the maker's inline grant runs.
    /// </summary>
    [Fact]
    public async Task SecureFromCreation_ForItsMaker_WhenTheCreatorShareLacksShare_TheInlineGrantRuns()
    {
        var run = await CreateSecureProjectForItsMakerAsync(
            queueFails: false,
            beforeRightsRead: id => _fixture.SeedShare(id, DataversePrincipalRef.User(Creator), "ReadAccess,WriteAccess,AppendAccess,AppendToAccess"));

        run.RightsReads.Should().ContainSingle();
        _fixture.OwningTeamOf(run.Created).Should().Be(SecureTeam, "created into isolation, owned by the Secure Record Owners team");
        _fixture.ShareMaskOf(run.Created, Creator).Should().Be(
            RecordShareLevels.MaskForRightsCsv("ReadAccess,WriteAccess,AppendAccess,AppendToAccess"), "the creator share as narrowed");
        run.Answered.Should().Be(AccessRights.Read | AccessRights.Write | AccessRights.Append | AccessRights.AppendTo, "Share is missing");
        run.InlinePasses.Should().Be(1, "the maker's own subject is evaluated in the request");
        run.Harness.Store.RowsOf(run.Created, ProjectAssignee).Should().ContainSingle()
            .Which.State.Should().Be(AssignedAccessState.PendingConfirmation, "the inline pass ran: Secure suggests, as it always has");
        run.Jobs.Should().ContainSingle("the full pass is still queued");
    }

    /// <summary>
    /// Condition 4b: a failed submit always grants inline. The creator share holds the full mask, but the pass was not submitted, so
    /// the maker's own subject is evaluated in the request (on a Secure record a suggestion, as the materializer decides), then the
    /// full pass runs inline.
    /// </summary>
    [Fact]
    public async Task SecureFromCreation_ForItsMaker_HoldingTheFullMask_WhenTheSubmitFails_TheMakersInlineGrantStillRuns()
    {
        var run = await CreateSecureProjectForItsMakerAsync(queueFails: true);

        run.RightsReads.Should().ContainSingle();
        run.Answered.Should().Be(RightsOfMask(AssignedAccessMaterializer.CollaborateMask), "the creator share holds the full mask");
        run.Jobs.Should().BeEmpty();
        run.InlinePasses.Should().Be(2, "the maker's own subject after the failed send, then the full pass");
        run.Harness.Store.RowsOf(run.Created, ProjectAssignee).Should().ContainSingle()
            .Which.State.Should().Be(AssignedAccessState.PendingConfirmation, "Secure: the materializer suggests, as it always has");
        _fixture.ShareMaskOf(run.Created, Creator).Should().Be(AssignedAccessMaterializer.CollaborateMask, "the creator share still opens the row");
    }
}
