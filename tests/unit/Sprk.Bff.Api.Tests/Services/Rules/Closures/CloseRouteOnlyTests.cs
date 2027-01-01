using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Closures.ClosureTestRig;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// #4428: a Task whose type records an Action when it is completed is completed by the closing route, by what finishes an interrupted close and by the engine itself, and by no other
/// path (<see cref="RenewalTaskCloseGuard"/>). Each test asks the check on the very row that is then closed, with the release the closing route reads and with renewals off.
/// </summary>
[Trait("Category", "Unit")]
public sealed class CloseRouteOnlyTests
{
    private static readonly EngineRunRoute ByAnAction = new(EngineRunKind.ActionClose, Guid.Parse("44280000-0000-4000-8000-00000000a11a"));

    private int _releaseReads;

    private Task<RecordOwnerResolution?> AskAsync(ClosureTestRig rig, Guid task) =>
        RenewalTaskCloseGuard.RefuseCompletionAsync(
            rig.Dataverse.Object, Options.Create(new IpRenewalsOptions { Enabled = false }),
            new ClosureReleaseInForce(Mock.Of<IServiceProvider>())
            {
                Source = _ =>
                {
                    _releaseReads++;
                    return Task.FromResult<ClosureRelease?>(rig.Release());
                },
            },
            task, NullLogger.Instance, CancellationToken.None);

    private async Task ShouldBeRefusedElsewhereAsync(ClosureTestRig rig, Guid task) =>
        (await AskAsync(rig, task))!.RefusalCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteCode, "the test's premise: no other path completes this Task");

    [Theory(DisplayName = "#4428 must-fire: a Task whose seal holds and one whose seal is missing, different or by another creator are refused alike, each with one read of the release in force")]
    [InlineData("holds", null)]
    [InlineData("no seal", EngineRowSeal.SealMissing)]
    [InlineData("another seal", EngineRowSeal.SealMismatch)]
    [InlineData("a changed stamp", EngineRowSeal.SealMismatch)]
    [InlineData("another creator", EngineRowSeal.NotAppCreated)]
    public async Task ATask_WhateverItsSeal_IsRefused(string seal, string? reason)
    {
        var rig = new ClosureTestRig();
        var row = rig.Rows[TaskA];
        switch (seal)
        {
            case "no seal": row.Attributes.Remove(EngineEventColumns.EngineSeal); break;
            case "another seal": row[EngineEventColumns.EngineSeal] = rig.Rows[SiblingB][EngineEventColumns.EngineSeal]; break;
            case "a changed stamp": row[EngineEventColumns.RuleVersion] = "4"; break;
            case "another creator": row[ClosureService.CreatedByColumn] = new EntityReference("systemuser", Forger); break;
        }

        EngineRowSeal.Verify(row, Engine).Reason.Should().Be(reason, "the test's premise");

        await ShouldBeRefusedElsewhereAsync(rig, TaskA);
        _releaseReads.Should().Be(1);
    }

    [Theory(DisplayName = "#4428: the Task type is taken as the row has it, also when the seal does not hold: refused when that type records an Action on completion, not refused when it records none")]
    [InlineData("PAT.REPORT.CLIENT", EventOutcomeTestData.RenewalTaskType, true)]
    [InlineData(EventOutcomeTestData.RenewalTaskType, "PAT.REPORT.CLIENT", false)]
    public async Task AChangedTypeCode_IsTakenAsTheRowHasIt(string sealedType, string storedType, bool refused)
    {
        var rig = new ClosureTestRig();
        var row = rig.Rows[TaskA];
        row[CreateTaskHandler.TypeCodeColumn] = sealedType;
        row.Sealed();
        row[CreateTaskHandler.TypeCodeColumn] = storedType;
        EngineRowSeal.Verify(row, Engine).Reason.Should().Be(EngineRowSeal.SealMismatch, "the test's premise");

        var answer = await AskAsync(rig, TaskA);

        answer?.RefusalCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteCode);
        (answer is not null).Should().Be(refused);
        _releaseReads.Should().Be(1);
    }

    [Theory(DisplayName = "#4428 must-not-fire: a row without the engine's stamps is a person's Task: it is not refused and the release in force is not read")]
    [InlineData(EngineEventColumns.Source)]
    [InlineData(EngineEventColumns.RuleKey)]
    public async Task ARowWithoutTheStamps_ReadsNoRelease(string without)
    {
        var rig = new ClosureTestRig();
        rig.Rows[TaskA].Attributes.Remove(without);

        (await AskAsync(rig, TaskA)).Should().BeNull();
        _releaseReads.Should().Be(0);
    }

    [Fact(DisplayName = "#4428 must-not-fire: the closing route completes the Task and records its Action")]
    public async Task TheClosingRoute_IsNotStopped()
    {
        var rig = new ClosureTestRig();
        await ShouldBeRefusedElsewhereAsync(rig, TaskA);

        var result = await rig.Service().CloseAsync(TaskA, Request(), rig.Caller(), bulk: false, "corr-4428", CancellationToken.None);

        result.Value.Should().NotBeNull(result.Refusal?.Detail);
        rig.Status(TaskA).Should().Be(EventStatusCode.Completed);
        rig.Claims.Rows.Should().ContainSingle();
        rig.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "#4428 must-not-fire: a close that ended after its write is finished: its Action is recorded")]
    public async Task TheFinisher_IsNotStopped()
    {
        var rig = await ListCloseRig.CreateAsync();
        await ShouldBeRefusedElsewhereAsync(rig.Rows, TaskA);
        ListCloseTests.EndAfter(rig, "the close");
        await rig.CloseAsync(rig.TheFirst);
        ListCloseTests.EndAfter(rig, "nothing");
        rig.Rows.Claims.Rows.Should().BeEmpty("the test's premise: the close is not finished");

        (await rig.FinishAsync()).Should().Be(new TaskCloseFinishRun(1, 1, 0, 0, 0, false));

        rig.Rows.Claims.Rows.Should().ContainSingle();
    }

    [Fact(DisplayName = "#4428 must-not-fire: the engine's own close of the Task by an Action is written")]
    public async Task TheEnginesOwnWrite_IsNotStopped()
    {
        var rig = new ClosureTestRig();
        var task = Guid.NewGuid();
        rig.Rows[task] = RenewalTask(task, "period:3/instruction");
        await ShouldBeRefusedElsewhereAsync(rig, task);
        var own = EngineRowSeal.Verify(rig.Rows[task], Engine).Verified!;

        var result = await rig.Writer().CloseByActionAsync(
            ByAnAction, new EngineEventActionClose(task, own.Stamp, SourceAction, ContentCompletionOutcome.Completed, Today, 1), CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Written);
        rig.Status(task).Should().Be(EventStatusCode.Completed);
    }

    [Fact(DisplayName = "#4428: the rules module registers the reader of the release in force that the check takes, one per request like the rule store it reads")]
    public void TheRulesModule_RegistersTheReader()
    {
        var services = new ServiceCollection();
        services.AddRulesModule();

        services.Should().ContainSingle(d => d.ServiceType == typeof(ClosureReleaseInForce)).Which.Lifetime.Should().Be(ServiceLifetime.Scoped);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetService<ClosureReleaseInForce>().Should().NotBeNull();
    }

    [Fact(DisplayName = "#4428: the release in force is the rule store's applied release; none applied answers none, and a fault is thrown")]
    public async Task TheReleaseInForce_IsTheAppliedOne()
    {
        var rig = new RulesStoreRig();
        var releases = new ClosureReleaseInForce(new ServiceCollection().AddSingleton(rig.Store).BuildServiceProvider());
        (await releases.ReadAsync(CancellationToken.None)).Should().BeNull("nothing is applied");

        (await rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        var release = (await releases.ReadAsync(CancellationToken.None))!;

        // The committed release: the reply to an Office action records an Action when it is completed and none when it is abandoned.
        CompletionActionEnqueuer.RecordsAnAction(TaskA, "PAT.RESP.OA", ContentCompletionOutcome.Completed, release.Catalog).Should().BeTrue();
        CompletionActionEnqueuer.RecordsAnAction(TaskA, "PAT.RESP.OA", ContentCompletionOutcome.Abandoned, release.Catalog).Should().BeFalse();

        await new ClosureReleaseInForce(new ServiceCollection().BuildServiceProvider()).Invoking(r => r.ReadAsync(CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>("no store is a fault, not the answer that no release is applied");
    }
}
