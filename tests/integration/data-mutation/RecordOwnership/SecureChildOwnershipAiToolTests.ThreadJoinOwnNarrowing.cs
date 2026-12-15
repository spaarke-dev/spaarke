using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// #4311 with #4331: the refresh a thread join runs after it re-files a message decides the message with its own narrowing, as
/// every other re-file writer does. A message a user set Restricted by hand keeps it when it joins a Standard matter's thread.
/// (master's refresh before #4311 wrote the parents' Standard over it.) Same world as the #4331 tests
/// (<c>SecureChildOwnershipAiToolTests.ThreadJoinAccessPermission.cs</c>), with the record column on communications.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    [Fact(DisplayName = "#4311/#4331 must not loosen: a message set Restricted by hand JOINING a Standard matter's thread stays Restricted, recorded as its own")]
    public async Task ThreadJoin_AMessageNarrowedByHand_IntoAStandardMattersThread_StaysRestricted_4311()
    {
        AStandardMessage_AndAThreadOfAMatterAt(StandardLevel);
        ShareWorld.CommunicationsHaveAccessRecordColumn = true;
        ShareWorld.Set("sprk_communication", JoiningMessage, AccessPermissionColumn, new OptionSetValue(RestrictedLevel));
        ShareWorld.Set("sprk_communication", JoiningMessage, AccessInheritance.Column,
            new AccessInheritance([$"sprk_matter:{OrdinaryMatter:D}"], false, StandardLevel, false, RestrictedLevel).Serialize());

        var assignment = await JoiningResolver(StepScopesWithTheAncestorServices()).ResolveAndAssignAsync(JoinRequest(), CancellationToken.None);

        assignment.Should().Be(ThreadAssignment.Anchored(JoinedThread, "sprk_matter", LeveledMatter), "the join landed");
        JoiningMessageAccessPermission().Should().Be(RestrictedLevel, "a re-file never lowers a message's own narrowing");
        var (record, _) = AccessInheritance.Parse(ShareWorld.ValueOf<string>("sprk_communication", JoiningMessage, AccessInheritance.Column));
        record!.OwnPermission.Should().Be(RestrictedLevel);
        record.Parents.Should().Contain($"sprk_communicationthread:{JoinedThread:D}", "the refresh ran: the record names the joined thread now");
    }

    // ── #4311 F2-1: the join INSIDE the step after a re-file (#2110) refreshes too ─────────────────────────────────────

    [Fact(DisplayName = "#4311 F2-1 must fire: a re-file to a Standard matter, then the step's join files the email under a Restricted matter's thread: it ends Restricted after the step")]
    public async Task RefileStep_AThreadlessEmailJoiningARestrictedMattersThread_EndsRestricted_4311()
    {
        AStandardMessage_AndAThreadOfAMatterAt(RestrictedLevel);
        AThreadlessEmail();

        // The re-file route's own completion step: its refresh runs FIRST, on the parents the re-file wrote (the Standard
        // OrdinaryMatter), then the step after the re-file, whose thread reconcile joins the thread of the Restricted matter.
        await RefileCompletionStep.AfterWriteAsync(
            "sprk_communication", JoiningMessage, ["sprk_regardingmatter"],
            new Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite.RefileOutcome { Written = true },
            () => Task.FromResult(false),
            SecureChildShareWorld.RestamperOver(() => ShareWorld),
            Children(JoiningResolver(StepScopesWithTheAncestorServices())),
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        _threadStamps.Should().ContainSingle("the step's thread reconcile joined the thread its conversation key found");
        JoiningMessageAccessPermission().Should().Be(RestrictedLevel,
            "the join filed the email under a Restricted matter's thread after the route's refresh ran, so the join refreshes it");
    }

    [Fact(DisplayName = "#4311 F2-1 must not fire: in the step after a re-file, a join that adds no parent (a Direct thread) opens no scope and does not refresh")]
    public async Task RefileStep_AThreadlessEmailJoiningADirectThread_DoesNotRefresh_4311()
    {
        AMessageFiledUnderTheOrdinaryMatter_AndAThreadOf(regardingMatter: null);
        AThreadlessEmail();
        // A stale stored value a refresh would raise: the matter the email is filed to reads Restricted, the email Standard.
        ShareWorld.Set("sprk_matter", OrdinaryMatter, AccessPermissionColumn, new OptionSetValue(RestrictedLevel));
        ShareWorld.Set("sprk_communication", JoiningMessage, AccessPermissionColumn, new OptionSetValue(StandardLevel));
        var hostScopes = StepScopesWithTheAncestorServices();
        var scopes = new Moq.Mock<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>();
        scopes.Setup(s => s.CreateScope()).Returns(() => hostScopes.CreateScope());

        await Children(JoiningResolver(scopes.Object)).AfterRefileAsync(
            "sprk_communication", JoiningMessage, () => Task.FromResult(false), CancellationToken.None);

        _threadStamps.Should().ContainSingle("the email joined the Direct thread");
        scopes.Verify(s => s.CreateScope(), Moq.Times.Never(), "a join that files the message under nothing opens no scope");
        ShareWorld.AccessPermissionWrites.Should().NotContain(w => w.Id == JoiningMessage, "the join ran no refresh");
        JoiningMessageAccessPermission().Should().Be(StandardLevel);
    }

    // ── #4311 F4-1: a join that runs no step does not fail when the scope for its refresh cannot be opened ─────────────

    [Fact(DisplayName = "#4311 F4-1: a join that runs no step but added a parent returns its assignment when its refresh scope cannot be opened, and logs a Warning")]
    public async Task SweepReconcile_AJoinThatRunsNoStep_WhenItsRefreshScopeCannotBeOpened_ReturnsTheAssignment_4311()
    {
        // The #2110 no-step join (the email joins the thread of the record it is filed to; the thread is a new filing parent),
        // while the host is shutting down: opening a scope throws. Before F4-1 the join reported failure after its write landed.
        AMessageFiledUnderTheOrdinaryMatter_AndAThreadOf(OrdinaryMatter);
        AThreadlessEmail();
        var scopes = new Moq.Mock<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>();
        scopes.Setup(s => s.CreateScope()).Throws(new ObjectDisposedException("IServiceProvider"));
        var log = new Sprk.Bff.Api.Tests.Services.Communication.CapturingLogger<ThreadResolver>();

        await JoiningResolver(scopes.Object, log).ReconcileThreadForFilingAsync(
            JoiningMessage, FilingReconcileHost.Standalone, CancellationToken.None);

        _threadStamps.Should().ContainSingle("the email joined the thread: its write landed");
        scopes.Verify(s => s.CreateScope(), Moq.Times.Once(), "the join added a parent, so it tried to open a scope for its refresh");
        log.Entries.Should().Contain(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning
                                          && e.Message.Contains("could not be refreshed", StringComparison.Ordinal)
                                          && e.Message.Contains(JoiningMessage.ToString(), StringComparison.OrdinalIgnoreCase)
                                          && e.Message.Contains(JoinedThread.ToString(), StringComparison.OrdinalIgnoreCase),
            "the missed refresh is named for an operator, ids only");
        log.Entries.Should().Contain(e => e.Message.Contains("Filing reconcile gave the threadless email", StringComparison.Ordinal),
            "the join returned its assignment");
        log.Entries.Should().NotContain(e => e.Message.Contains("Thread resolution failed", StringComparison.Ordinal),
            "the join did not report failure");
    }
}
