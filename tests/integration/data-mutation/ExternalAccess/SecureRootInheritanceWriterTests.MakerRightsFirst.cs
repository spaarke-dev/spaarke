using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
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
/// full rights only for a member of the owner team — this maker is none — so the answer is exactly what the creator share gives.</remarks>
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

    private sealed record SecureMakerRun(
        Guid Created, int InlinePasses, IReadOnlyList<(Guid Principal, string EntitySet, Guid Record)> RightsReads,
        AccessRights? Answered, int QueuedJobs, Harness Harness);

    /// <summary>A secure-from-creation project whose Assigned To is its maker's (the creator's) own contact.</summary>
    private async Task<SecureMakerRun> CreateSecureProjectForItsMakerAsync(bool queueFails)
    {
        var harness = new Harness { Participations = new(new RootRecordFlags(IsSecure: true, IsRestricted: false)) };
        harness.Contact(ProjectAssignee);
        // The maker's contact is linked to the maker (the creator), as Dataverse links a user's primary contact.
        harness.Store.UsersByLink.GetOrAdd(ProjectAssignee, _ => new List<AssignedLinkCandidate>())
            .Add(new AssignedLinkCandidate(Creator, ProjectAssignee, Guid.NewGuid(), false, 0, null, false));
        harness.Identities.AddSystemUser(Creator, Guid.NewGuid(), $"{Creator:N}@firm.example", primaryContactId: ProjectAssignee);

        var secureOwnerTeamMembers = new HashSet<Guid>(); // the maker is not a member of the Secure Record Owners team
        var reads = new List<(Guid, string, Guid)>();
        AccessRights? answered = null;
        var rights = new Mock<IDataverseRecordShareService>(MockBehavior.Strict);
        rights.Setup(s => s.GetPrincipalRightsOrUnknownAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid principal, string set, Guid id, CancellationToken _) =>
            {
                reads.Add((principal, set, id));
                var mask = _fixture.ShareMaskOf(id, principal)
                    | (harness.Shares.MaskOf("sprk_project", id, DataversePrincipalRef.User(principal)) ?? 0);
                var held = RightsOfMask(mask)
                    | (secureOwnerTeamMembers.Contains(principal) ? RightsOfMask(RecordShareLevels.MaskForRightsCsv(RecordShareLevels.FullAccessRights)) : AccessRights.None);
                answered = held;
                return Task.FromResult<AccessRights?>(held);
            });

        var queued = 0;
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
                .Callback(() => Interlocked.Increment(ref queued))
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
        ShouldBeSecure(created, "created into isolation and completed before the \"Assigned *\" step");
        return new SecureMakerRun(created, inlinePasses, reads, answered, queued, harness);
    }

    /// <summary>
    /// The pass was queued: the maker's rights, read after isolation completed, are exactly what the creator share gives (provisioning's
    /// creator rights are the Collaborate mask the "Assigned *" share would write), so the inline grant is skipped — only because of
    /// that share and only because the queued pass was submitted. The maker, not a member of the owner team, can open the row.
    /// </summary>
    [Fact]
    public async Task SecureFromCreation_ForItsMaker_NotAnOwnerTeamMember_TheCreatorShareGivesTheExactMask_SoTheQueuedPassGrants()
    {
        var run = await CreateSecureProjectForItsMakerAsync(queueFails: false);

        run.RightsReads.Should().ContainSingle().Which.Should().Be((Creator, "sprk_projects", run.Created));
        _fixture.ShareMaskOf(run.Created, Creator).Should().Be(RecordShareLevels.MaskForRightsCsv(ProvisionProjectEndpoint.CreatorAccessRights),
            "the creator share was written before the \"Assigned *\" step");
        run.Answered.Should().Be(RightsOfMask(AssignedAccessMaterializer.CollaborateMask),
            "the maker holds exactly the creator share's rights: nothing from the Secure Record Owners team");
        run.QueuedJobs.Should().Be(1, "the full pass was submitted");
        run.InlinePasses.Should().Be(0, "the creator share already gives the exact mask and the pass was queued");
        run.Harness.Store.RowsOf(run.Created, ProjectAssignee).Should().BeEmpty("nothing is written for the maker in the request");
        run.Answered!.Value.Should().HaveFlag(AccessRights.Read, "049b: the creator share lets the maker open the row");
    }

    /// <summary>
    /// The same secure create with the queue down: the rights are held, but the pass was not submitted, so the maker's own subject is
    /// evaluated in the request (on a Secure record a suggestion, as the materializer decides), then the full pass runs inline.
    /// </summary>
    [Fact]
    public async Task SecureFromCreation_ForItsMaker_NotAnOwnerTeamMember_WhenTheQueueIsDown_TheMakerIsEvaluatedInline()
    {
        var run = await CreateSecureProjectForItsMakerAsync(queueFails: true);

        run.RightsReads.Should().ContainSingle();
        run.QueuedJobs.Should().Be(0);
        run.InlinePasses.Should().Be(2, "the maker's own subject after the failed send, then the full pass");
        run.Harness.Store.RowsOf(run.Created, ProjectAssignee).Should().ContainSingle()
            .Which.State.Should().Be(AssignedAccessState.PendingConfirmation, "Secure: the materializer suggests, as it always has");
        _fixture.ShareMaskOf(run.Created, Creator).Should().Be(AssignedAccessMaterializer.CollaborateMask, "the creator share still opens the row");
    }
}
