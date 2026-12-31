using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;
using World = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// Task 405l: what the renewal check's reader gives of the claims, the completion Actions and the failed runs of a page's rights, and what it costs. What is said of them is
/// <see cref="RenewalCheckEndedPeriodTests"/>'.
/// </summary>
public sealed class RenewalCheckReaderCompletionsTests
{
    private static readonly Guid Other = Guid.Parse("405a0000-0000-4000-8000-00000000ac02");

    private static bool AsksForActions(QueryExpression query) =>
        query.EntityName == EngineEventColumns.Table && query.Criteria.FilterOperator == LogicalOperator.Or;

    [Fact(DisplayName = "405l: the claims and completion Actions of each right come with the page, each to its own right and period; one that is not verified is neither")]
    public async Task ClaimsAndCompletions_ComeWithThePage()
    {
        var world = await World.CreateAsync();
        world.AddClaim(1);
        world.AddClaim(2, action: Other, isSealed: false);
        world.AddClaim(1, right: World.RightB, action: Other);
        var paid = world.AddCompletion(1);
        world.AddCompletion(2, isSealed: false);
        world.AddCompletion(3, change: r => r[EngineEventColumns.IntentKey] = "of no period");

        var read = await world.ReadAsync(World.RightA, World.RightB);

        var right = read[0].Right!;
        right.Claims.Should().ContainSingle();
        right.Claims[1].SourceAction.Should().Be(World.Action);
        right.Completions.Should().ContainSingle().Which.Should().Match<RenewalCompletionAction>(a => a.Id == paid.Id && a.Period == 1 && a.TypeCode == World.PaidAction);
        read[1].Right!.Claims[1].SourceAction.Should().Be(Other);
        read[1].Right!.Completions.Should().BeEmpty();
    }

    [Fact(DisplayName = "405l: an Action has rows when a verified Task or claim was made from it by a run; an unverified one, and one whose key is another Action's, prove nothing")]
    public async Task ActionsWithRows_AreProvedByTheirKey()
    {
        var world = await World.CreateAsync();
        var (byTask, unverified, byLinkOnly) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        world.AddClaim(1);
        world.AddTask("period:2/due", change: r => Names(r, byTask, World.KeyOf(byTask, "period:2/due")));
        world.AddTask("period:2/grace", isSealed: false, change: r => Names(r, unverified, World.KeyOf(unverified, "period:2/grace")));
        world.AddTask("period:3/due", change: r => Names(r, byLinkOnly, World.KeyOf(World.Action, "period:3/due")));

        (await world.RightAsync()).ActionsWithRows.Should().BeEquivalentTo([World.Action, byTask]);

        static void Names(Entity row, Guid action, string key) =>
            (row[EngineEventColumns.SourceAction], row[EngineEventColumns.IntentKey]) = (new EntityReference(EngineEventColumns.Table, action), key);
    }

    [Fact(DisplayName = "405l: the Actions with a failed run are told for the rule's Actions, the periods' completion Actions and the ones a Task names; a run that ended well is not one")]
    public async Task ActionsWithFailedRun_AreTold()
    {
        var world = await World.CreateAsync();
        world.AddAction();
        world.AddAction(Other);
        var completion = world.AddCompletion(1).Id;
        world.AddRun(status: RulesRunStatus.Failed, error: "x");
        world.AddRun(action: Other);
        world.AddRun(action: completion, status: RulesRunStatus.Failed, error: "x", planned: false);

        var read = await world.ReadAsync(World.RightA, World.RightB);

        read[0].Right!.ActionsWithFailedRun.Should().BeEquivalentTo([World.Action, completion]);
        read[1].Right!.ActionsWithFailedRun.Should().BeEmpty();
    }

    [Fact(DisplayName = "405l: the runs of a completion Action are known, with the code they ended with, and the comparison is told of the runs it was told of before")]
    public async Task RunsOfACompletionAction_AreKnownAndNotCompared()
    {
        var world = await World.CreateAsync();
        world.AddAction();
        world.AddRun();
        var completion = world.AddCompletion(1, World.LapseAction).Id;
        world.AddRun(action: completion, status: RulesRunStatus.Failed, error: "facts.unavailable", planned: false);

        var runs = await world.RunsAsync(await world.RightAsync());

        runs.Runs.Should().ContainSingle();
        runs.Known.Select(r => (r.ActionId, r.FailedWith, r.Applied, r.HasPlan)).Should().BeEquivalentTo(
            [(World.Action, (string?)null, true, true), (completion, "facts.unavailable", false, false)]);
        runs.Known.Single(r => r.ActionId == World.Action).Periods.Should().Equal(new Dictionary<(string, int), bool> { [(world.Slot, 1)] = true });
    }

    [Fact(DisplayName = "405l: a page asks once for its Actions and once for the failed runs, however many rights it has")]
    public async Task ThePage_AsksOnce()
    {
        var world = await World.CreateAsync();
        world.AddAction();
        world.AddAction(Other, right: World.RightB);

        await world.ReadAsync(World.RightA, World.RightB);

        world.Queries.Count(AsksForActions).Should().Be(1);
        world.Queries.Count(World.AsksForFailedRuns).Should().Be(1);
    }

    [Theory(DisplayName = "405l: when the Actions of a page, or its failed runs, cannot be read, every right of it could not be checked")]
    [InlineData(true, RenewalReadCodes.ActionsUnavailable)]
    [InlineData(false, RenewalReadCodes.RunsUnavailable)]
    public async Task AFaultOfThePagesReads_IsSaidOfEveryRight(bool ofActions, string code)
    {
        var world = await World.CreateAsync();
        world.AddAction();
        world.Fault = q => (ofActions ? AsksForActions(q) : World.AsksForFailedRuns(q)) ? new TimeoutException() : null;

        (await world.ReadAsync(World.RightA, World.RightB)).Select(r => (r.Code, r.Right)).Should().Equal((code, null), (code, null));
    }

    [Fact(DisplayName = "405l: the release of the claims is read once for a tick, however many periods and rights name it")]
    public async Task TheRelease_IsReadOnce()
    {
        var world = await World.CreateAsync();
        foreach (var period in new[] { 1, 2 })
        {
            world.AddRow(period, outcome: (int)IpFactCodes.OutcomePaid);
            world.AddClaim(period);
            world.AddCompletion(period);
        }

        world.States(recorded: 2, paid: 2, open: null);
        var (asked, release, reader, seal) = (0, world.ReleaseRead, world.Reader(), await world.SealAsync());
        world.ReleaseRead = id =>
        {
            asked++;
            return release(id);
        };
        var right = await world.RightAsync();

        for (var i = 0; i < 2; i++)
            (await reader.ReadCompletionsAsync(right, null, RenewalPeriodQuestions.None, seal, CancellationToken.None)).Code.Should().BeNull();

        asked.Should().Be(1);
    }

    [Fact(DisplayName = "405l: a right whose ended periods have all of it costs no read but the release's")]
    public async Task WhatIsThere_CostsNoRead()
    {
        var world = await World.CreateAsync();
        world.AddRow(1, outcome: (int)IpFactCodes.OutcomePaid);
        world.States(recorded: 1, paid: 1, open: null);
        world.AddClaim(1);
        var completion = world.AddCompletion(1).Id;
        world.AddTask("period:2/due", change: r => (r[EngineEventColumns.SourceAction], r[EngineEventColumns.IntentKey]) =
            (new EntityReference(EngineEventColumns.Table, completion), World.KeyOf(completion, "period:2/due")));
        var right = await world.RightAsync();
        var seal = await world.SealAsync();
        world.Queries.Clear();

        var found = await world.Reader().ReadCompletionsAsync(right, null, RenewalPeriodQuestions.None, seal, CancellationToken.None);

        world.Queries.Should().BeEmpty();
        (found.Code, found.WithoutClaim.Count, found.WithoutAction.Count, found.BesideAnOpenRow.Count, found.WithoutRun.Count).Should().Be((null, 0, 0, 0, 0));
    }

    [Fact(DisplayName = "405l: the caller's own cancellation is thrown from the read of ended periods, and is no code")]
    public async Task Cancellation_IsThrown()
    {
        var world = await World.CreateAsync();
        world.AddRow(1, outcome: (int)IpFactCodes.OutcomePaid);
        world.States(recorded: 1, paid: 1, open: null);
        var right = await world.RightAsync();
        var seal = await world.SealAsync();
        using var stop = new CancellationTokenSource();
        world.Fault = _ =>
        {
            stop.Cancel();
            return new OperationCanceledException(stop.Token);
        };

        await world.Reader().Invoking(r => r.ReadCompletionsAsync(right, null, RenewalPeriodQuestions.None, seal, stop.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory(DisplayName = "405l: how a period ended, for every outcome a row can have")]
    [InlineData("NoOutcome", "None")]
    [InlineData("OnHold", "None")]
    [InlineData("Paid", "Paid")]
    [InlineData("PaidOtherChannel", "Paid")]
    [InlineData("PaidOtherChannelAtCreation", "Paid")]
    [InlineData("NotPayable", "NotPayable")]
    [InlineData("Abandoned", "Abandoned")]
    [InlineData("StandingAbandoned", "AbandonedByInstruction")]
    [InlineData("Lapsed", "WithoutCompletion")]
    [InlineData("Cancelled", "WithoutCompletion")]
    [InlineData("NotPaid", "WithoutCompletion")]
    public void HowAPeriodEnded(string outcome, string end) =>
        RenewalCheckRight.EndOf(Enum.Parse<Spaarke.Rules.Evaluation.Cycles.RenewalPeriodOutcome>(outcome)).ToString().Should().Be(end);
}
