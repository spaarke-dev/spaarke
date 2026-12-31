using Microsoft.Xrm.Sdk;
using NodaTime;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;
using States = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalFindingTaskStates;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>Task 405m: what the store keeps of the Task that shows a right's findings, and of its lines.</summary>
public sealed class RenewalFindingStoreTests
{
    private static readonly Guid Right = Guid.Parse("405a0000-0000-4000-8000-0000000000a1");
    private static readonly Guid Other = Guid.Parse("405a0000-0000-4000-8000-0000000000b2");
    private static readonly LocalDate Date = new(2027, 2, 16);

    private static readonly RenewalFindingTaskRow Task = new(Guid.Parse("405a0000-0000-4000-8000-0000000000f1"), 2, States.Made)
    {
        TextHash = "beef",
        Assigned = Guid.Parse("405a0000-0000-4000-8000-0000000000f2"),
        Asked = Guid.Parse("405a0000-0000-4000-8000-0000000000f3"),
    };

    private static readonly RenewalFindingLineRow Shown = new(1, RenewalMembers.Due, Date);
    private static readonly RenewalFindingLineRow Quiet = new(1, RenewalMembers.Grace, Date, Date.PlusDays(14));
    private static readonly RenewalFindingLineRow General = new(null, null, null);

    private readonly RenewalCheckWorld _world = new();

    [Fact]
    public async Task WhatIsStored_IsReadAgain_InOneTransaction()
    {
        await RecordAsync(Task, Shown, Quiet, General);

        var rows = await ReadAsync();
        Assert.Equal(1, _world.Writes);
        Assert.Equal(Task, rows.FindingTask(Right));
        Assert.Equal(new HashSet<RenewalFindingLineRow> { Shown, Quiet, General }, rows.FindingLines(Right).ToHashSet());
        Assert.Null(rows.FindingTask(Other));
        Assert.Empty(rows.FindingLines(Other));
        Assert.Empty(rows.Findings(new RenewalCheckKey(Right, null)));
        Assert.All(_world.Rows, r => Assert.Empty(r.Attributes.Keys.Except([.. Column.All.Keys, Column.Name, "createdby", "createdon", "modifiedby", "versionnumber"])));
        Assert.Equal(RenewalWriteOutcome.Unchanged, (await RecordAsync(Task, Shown, Quiet, General)).Outcome);
    }

    [Fact]
    public async Task ALineThatIsGone_KeepsItsRow_WithNoStateAndNoDates()
    {
        await RecordAsync(Task, Shown, Quiet);

        await RecordAsync(Task, Shown);

        Assert.Equal([Shown], (await ReadAsync()).FindingLines(Right));
        Assert.Equal(3, _world.Rows.Count);
        var gone = _world.Rows.Single(r => r.GetAttributeValue<string>(Column.Member) == RenewalMembers.Grace);
        Assert.Null(gone.GetAttributeValue<string>(Column.CheckState));
        Assert.Null(gone.GetAttributeValue<DateTime?>(Column.QuietUntil));
        Assert.Null(gone.GetAttributeValue<DateTime?>(Column.DueDate));
        await RecordAsync(Task, Shown, Quiet);
        Assert.Equal(3, _world.Rows.Count);
    }

    /// <summary>The numbers of the notices are another writer's, and stay.</summary>
    [Fact]
    public async Task TheNumbersOfTheNotices_Stay()
    {
        await RecordAsync(Task);
        var id = _world.Rows.Single().Id;
        _world.Change(id, RenewalCheckWorld.App, (Column.NoticesDue, 3), (Column.NoticesSent, 2));

        await RecordAsync(Task with { State = States.Quieted });

        Assert.Equal((3, 2, States.Quieted), (_world.Row(id)[Column.NoticesDue], _world.Row(id)[Column.NoticesSent], _world.Row(id)[Column.CheckState]));
    }

    [Fact]
    public async Task ARowThatChangedMeanwhile_WritesNothing()
    {
        await RecordAsync(Task, Shown);
        var read = await ReadAsync();
        _world.Change(_world.Rows.First(r => r.Contains(Column.FindingTaskId)).Id, RenewalCheckWorld.App, (Column.NoticesDue, 1));

        var write = await _world.Store.RecordFindingTaskAsync(Right, Task with { State = States.Making }, [Quiet], read, _world.NotChanged, default);

        Assert.Equal(RenewalWriteOutcome.Conflict, write.Outcome);
        Assert.Equal([Shown], (await ReadAsync()).FindingLines(Right));
    }

    [Fact]
    public async Task ARowAPersonChanged_IsThere_AndIsNotUsed()
    {
        await RecordAsync(Task);
        _world.Change(_world.Rows.Single().Id, RenewalCheckWorld.Person);

        var rows = await ReadAsync();

        Assert.Null(rows.FindingTask(Right));
        Assert.True(rows.HasRowOf(RenewalCheckRowKind.FindingTask, Right));
        Assert.False(rows.HasRowOf(RenewalCheckRowKind.FindingTask, Other));
    }

    /// <summary>The ids are stored: a change of how they are computed would leave every stored row behind.</summary>
    [Fact]
    public async Task TheRows_AreAtTheirOwnIds_ForEachRightPeriodAndMember()
    {
        await RecordAsync(Task, Shown, Quiet, General, Shown with { Period = 2 });

        Assert.Equal(5, _world.Rows.Select(r => r.Id).Distinct().Count());
        await Assert.ThrowsAsync<InvalidOperationException>(() => RecordAsync(Task, Shown, Shown with { ShownDate = Date.PlusDays(1) }));
    }

    private async Task<RenewalWriteResult> RecordAsync(RenewalFindingTaskRow task, params RenewalFindingLineRow[] lines) =>
        await _world.Store.RecordFindingTaskAsync(Right, task, lines, await ReadAsync(), _world.NotChanged, default);

    private Task<RenewalCheckRows> ReadAsync() => _world.Store.ReadAsync([Right], _world.NotChanged, default);
}
