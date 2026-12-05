using FluentAssertions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Tests.Api.Mcp.Playbooks;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression.Ai;

/// <summary>
/// #3731 (found by the uac-r2 access-check review for #3716): the <c>spaarke_run_playbook</c> start read the playbook row and
/// its four N:N lists twice (the run decision, then the analysis create decision, both only for <c>IsPublic</c>). The N:N half
/// is <see cref="Issue3731_ConcurrentRelationshipReadsTests"/>.
/// </summary>
/// <remarks>
/// The playbook-use decisions run through the REAL <see cref="PlaybookAuthorizationFilter.AuthorizePlaybookRunAsync"/> and
/// <see cref="AnalysisAuthorizationFilter.AuthorizeAnalysisCreateAsync"/> over the REAL authorization stack of
/// <see cref="PlaybookRunWorld"/> (substituted at the access-data and playbook-service boundaries only), on ONE request, as
/// <c>DetachedPlaybookRunner.StartReservedAsync</c> runs them. What is pinned: the row is read once per request; a read that throws
/// still denies and is never remembered (the next decision of the same request, and the next request, read again); the caller's
/// own rights on a non-public row are still asked by each decision (the memo keeps a row, never an authorization answer).
/// </remarks>
public sealed class Issue3731_PlaybookStartReadsTests
{
    private const string Documents = "sprk_documents";
    private const string Playbooks = "sprk_analysisplaybooks";

    private static async Task<(PlaybookRunAuthorization Run, AnalysisCreateAuthorization Create)> StartDecisionsAsync(
        PlaybookRunWorld world, Microsoft.AspNetCore.Http.HttpContext http, Guid playbookId, Guid documentId)
    {
        // The order DetachedPlaybookRunner.StartReservedAsync runs them in: the run decision, then (through
        // AnalysisStartService.StartAsCallerAsync) the analysis create decision, on the same request.
        var run = await PlaybookAuthorizationFilter.AuthorizePlaybookRunAsync(http, playbookId, [documentId], null, CancellationToken.None);
        var create = await AnalysisAuthorizationFilter.AuthorizeAnalysisCreateAsync(
            http, new CreateAnalysisRequest("Copilot playbook run", documentId, [], [], [], playbookId), CancellationToken.None);
        return (run, create);
    }

    /// <summary>A document the caller may both run on (Read) and file the analysis under (Read + AppendTo), and the Create privilege.</summary>
    private static Guid AttachableDocument(PlaybookRunWorld world, Guid documentId)
    {
        world.Host.Access.Grant(Documents, documentId, AccessRights.Read | AccessRights.AppendTo);
        world.Host.Probe.HeldPrivileges.Add(AnalysisAuthorizationFilter.CreateAnalysisPrivilege);
        return documentId;
    }

    private static int PlaybookReads(PlaybookRunWorld world, Guid playbookId) =>
        world.Host.Playbooks.Invocations.Count(i =>
            i.Method.Name == nameof(IPlaybookService.GetPlaybookAsync) && (Guid)i.Arguments[0] == playbookId);

    [Fact]
    public async Task StartRequest_RunThenCreateDecision_ReadsThePublicPlaybookOnce_AndBothAllow()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, document) = world.AllowedRun();
        var documentId = AttachableDocument(world, document);

        var (run, create) = await StartDecisionsAsync(world, world.CallerContext(), playbookId, documentId);

        run.IsAllowed.Should().BeTrue(run.ReasonCode);
        create.IsAllowed.Should().BeTrue(create.ReasonCode);
        create.AuthorizedPlaybookId.Should().Be(playbookId);
        PlaybookReads(world, playbookId).Should().Be(1, "#3731: the second decision of the same request takes the row the first one read");
    }

    [Fact]
    public async Task StartRequest_PrivatePlaybook_RowReadOnce_ButTheCallersRightsAreAskedByEachDecision()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var playbookId = Guid.NewGuid();
        world.Host.PrivatePlaybook(playbookId);
        world.Host.NodesOf(playbookId, Sprk.Bff.Api.Services.Ai.Nodes.ExecutorType.AiAnalysis);
        world.Host.Access.Grant(Playbooks, playbookId, AccessRights.Read);
        var documentId = AttachableDocument(world, world.Host.ReadableDocument());

        var (run, create) = await StartDecisionsAsync(world, world.CallerContext(), playbookId, documentId);

        run.IsAllowed.Should().BeTrue(run.ReasonCode);
        create.IsAllowed.Should().BeTrue(create.ReasonCode);
        PlaybookReads(world, playbookId).Should().Be(1);
        world.Host.Access.Calls.Count(c => c.Set == Playbooks && c.Id == playbookId).Should().Be(2,
            "the memo keeps the playbook row, never an authorization answer: each decision asks the caller's own rights");
    }

    [Fact]
    public async Task StartRequest_PrivatePlaybookTheCallerMayNotUse_IsStillRefusedByBothDecisions()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var playbookId = Guid.NewGuid();
        world.Host.PrivatePlaybook(playbookId);
        world.Host.NodesOf(playbookId, Sprk.Bff.Api.Services.Ai.Nodes.ExecutorType.AiAnalysis);
        var documentId = AttachableDocument(world, world.Host.ReadableDocument());

        var (run, create) = await StartDecisionsAsync(world, world.CallerContext(), playbookId, documentId);

        run.Outcome.Should().Be(PlaybookRunAuthorizationOutcome.PlaybookUnavailable);
        create.Outcome.Should().Be(AnalysisCreateAuthorizationOutcome.Refused);
        PlaybookReads(world, playbookId).Should().Be(1);
    }

    [Fact]
    public async Task StartRequest_PlaybookReadThrows_BothDecisionsDeny_AndTheFaultIsNotRemembered()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, document) = world.AllowedRun();
        var documentId = AttachableDocument(world, document);
        world.Host.Playbooks.Setup(p => p.GetPlaybookAsync(playbookId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("dataverse"));

        var (run, create) = await StartDecisionsAsync(world, world.CallerContext(), playbookId, documentId);

        run.Outcome.Should().Be(PlaybookRunAuthorizationOutcome.PlaybookUnavailable, "a faulted playbook read denies (fail closed)");
        create.Outcome.Should().Be(AnalysisCreateAuthorizationOutcome.Refused);
        create.ReasonCode.Should().Be(FinanceAuthorizationFilter.SystemFailureReasonCode);
        PlaybookReads(world, playbookId).Should().Be(2, "a read that threw is never remembered: the second decision reads again");
    }

    [Fact]
    public async Task StartRequest_PlaybookReadFaultsOnce_TheNextDecisionOfTheSameRequestReadsAgain()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, document) = world.AllowedRun();
        var documentId = AttachableDocument(world, document);
        world.Host.Playbooks.SetupSequence(p => p.GetPlaybookAsync(playbookId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("dataverse"))
            .ReturnsAsync(new PlaybookResponse { Id = playbookId, Name = "Playbook", IsPublic = true });

        var (run, create) = await StartDecisionsAsync(world, world.CallerContext(), playbookId, documentId);

        run.Outcome.Should().Be(PlaybookRunAuthorizationOutcome.PlaybookUnavailable);
        create.IsAllowed.Should().BeTrue("the second decision read the row again and found it public");
        PlaybookReads(world, playbookId).Should().Be(2);
    }

    [Fact]
    public async Task OneRequest_TwoPlaybooks_APublicRowNeverStandsInForAPrivateOne()
    {
        // The chat path decides several playbook ids on one request (AiAuthorizationFilter), so the memo's key is the id: a public
        // playbook decided first must not let a private one the caller may not use pass on its row.
        await using var world = await PlaybookRunWorld.StartAsync();
        var (publicId, document) = world.AllowedRun();
        var privateId = Guid.NewGuid();
        world.Host.PrivatePlaybook(privateId);
        world.Host.NodesOf(privateId, Sprk.Bff.Api.Services.Ai.Nodes.ExecutorType.AiAnalysis);
        var http = world.CallerContext();

        var first = await PlaybookAuthorizationFilter.AuthorizePlaybookRunAsync(http, publicId, [document], null, CancellationToken.None);
        var second = await PlaybookAuthorizationFilter.AuthorizePlaybookRunAsync(http, privateId, [document], null, CancellationToken.None);

        first.IsAllowed.Should().BeTrue(first.ReasonCode);
        second.Outcome.Should().Be(PlaybookRunAuthorizationOutcome.PlaybookUnavailable, "the private playbook is decided on its own row and rights");
        PlaybookReads(world, publicId).Should().Be(1);
        PlaybookReads(world, privateId).Should().Be(1);
        world.Host.Access.Calls.Count(c => c.Set == Playbooks && c.Id == privateId).Should().Be(1, "the caller's rights on the private row were asked");
    }

    [Fact]
    public async Task StartRequest_PlaybookNotFound_BothDecisionsDeny_AndTheMissIsNotRemembered()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, document) = world.AllowedRun();
        var documentId = AttachableDocument(world, document);
        world.Host.Playbooks.Setup(p => p.GetPlaybookAsync(playbookId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((PlaybookResponse?)null);

        var (run, create) = await StartDecisionsAsync(world, world.CallerContext(), playbookId, documentId);

        run.IsAllowed.Should().BeFalse();
        create.IsAllowed.Should().BeFalse();
        PlaybookReads(world, playbookId).Should().Be(2, "a playbook not found is not remembered: the second decision reads again");
    }

    [Fact]
    public async Task ANewRequest_ReadsThePlaybookAgain_NothingIsSharedAcrossRequests()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, document) = world.AllowedRun();

        var first = await PlaybookAuthorizationFilter.AuthorizePlaybookRunAsync(
            world.CallerContext(traceId: "first"), playbookId, [document], null, CancellationToken.None);
        var second = await PlaybookAuthorizationFilter.AuthorizePlaybookRunAsync(
            world.CallerContext(traceId: "second"), playbookId, [document], null, CancellationToken.None);

        first.IsAllowed.Should().BeTrue();
        second.IsAllowed.Should().BeTrue();
        PlaybookReads(world, playbookId).Should().Be(2);
    }

    [Fact]
    public async Task WithNoRequest_TheDecisionReadsEveryTime()
    {
        var id = Guid.NewGuid();
        var playbooks = new Mock<IPlaybookService>();
        playbooks.Setup(p => p.GetPlaybookAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PlaybookResponse { Id = id, IsPublic = true });

        (await PlaybookAuthorizationFilter.BuildPlaybookUseCheckAsync(playbooks.Object, id, "s", CancellationToken.None)).Should().BeNull();
        (await PlaybookAuthorizationFilter.BuildPlaybookUseCheckAsync(playbooks.Object, id, "s", CancellationToken.None)).Should().BeNull();

        playbooks.Verify(p => p.GetPlaybookAsync(id, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }
}
