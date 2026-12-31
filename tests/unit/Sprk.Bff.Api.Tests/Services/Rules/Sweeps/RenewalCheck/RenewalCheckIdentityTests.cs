using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>Task 405l: whether this application is still the one that wrote the engine's rows, and the one alert when it is not.</summary>
public sealed class RenewalCheckIdentityTests
{
    private static readonly Guid App = RenewalCheckWorld.App;
    private static readonly Guid FormerApp = RenewalCheckWorld.FormerApp;
    private static readonly Guid Person = RenewalCheckWorld.Person;

    private readonly RenewalCheckWorld _world = new();

    [Fact]
    public async Task NoRunStateRowAndNoRuns_IsNotChanged()
    {
        var answer = await _world.Question.AskAsync(default);

        Assert.Equal((RenewalIdentityState.NotChanged, App), (answer.State, answer.Confirmed()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARunStateRowOfThisApplicationOrOfAPerson_IsNotChanged(bool own)
    {
        PutRunState(own ? App : Person);
        _world.AddRun(FormerApp);

        Assert.Equal(RenewalIdentityState.NotChanged, (await _world.Question.AskAsync(default)).State);
        Assert.Single(_world.Rows);
    }

    [Fact]
    public async Task ARunStateRowOfAnotherApplicationUser_IsChanged()
    {
        PutRunState(FormerApp);
        _world.AddRun(App);

        Assert.Equal(RenewalIdentityState.Changed, (await _world.Question.AskAsync(default)).State);
    }

    [Fact]
    public async Task RunsOfAnotherApplicationUserAndNoneOfThisOne_IsChanged()
    {
        _world.AddRun(Person);
        _world.AddRun(FormerApp);

        Assert.Equal(RenewalIdentityState.Changed, (await _world.Question.AskAsync(default)).State);
    }

    [Theory]
    [InlineData("one-of-its-own")]
    [InlineData("for-a-person")]
    [InlineData("of-people")]
    public async Task OtherRuns_AreNotChanged(string runs)
    {
        _world.AddRun(runs == "of-people" ? Person : FormerApp, runs == "for-a-person" ? Person : null);
        if (runs == "one-of-its-own")
            _world.AddRun(App);

        Assert.Equal(RenewalIdentityState.NotChanged, (await _world.Question.AskAsync(default)).State);
    }

    [Theory]
    [InlineData(49, RenewalIdentityState.NotChanged)]
    [InlineData(50, RenewalIdentityState.Changed)]
    public async Task OnlyTheNewestFiftyRunsCount(int newer, object expected)
    {
        _world.AddRun(App);
        for (var i = 0; i < newer; i++)
            _world.AddRun(FormerApp);

        Assert.Equal((RenewalIdentityState)expected, (await _world.Question.AskAsync(default)).State);
    }

    [Theory]
    [InlineData("identity-faults")]
    [InlineData("identity-empty")]
    [InlineData("run-state-read-faults")]
    [InlineData("run-read-faults")]
    [InlineData("run-state-creator-unreadable")]
    [InlineData("run-state-creator-missing")]
    [InlineData("run-creator-unreadable")]
    [InlineData("run-creator-missing")]
    public async Task WhatCannotBeRead_GivesNoConclusion_NoAlertAndNoWrite(string what)
    {
        var fault = new TimeoutException("the read timed out");
        switch (what)
        {
            case "identity-faults":
                _world.IdentityFault = fault;
                break;
            case "identity-empty":
                _world.Identity = Guid.Empty;
                break;
            case "run-state-read-faults":
                _world.ReadFault = (Column.Table, 1, fault);
                break;
            case "run-read-faults":
                _world.ReadFault = (RunRecorder.RunEntity, 1, fault);
                break;
            case "run-state-creator-unreadable":
                PutRunState(FormerApp);
                _world.UnreadableUsers.Add(FormerApp);
                break;
            case "run-state-creator-missing":
                PutRunState(FormerApp).Attributes.Remove("createdby");
                break;
            case "run-creator-unreadable":
                _world.AddRun(FormerApp);
                _world.UnreadableUsers.Add(FormerApp);
                break;
            default:
                _world.AddRun(null);
                break;
        }

        var answer = await _world.Question.AskAsync(default);

        Assert.Equal(RenewalIdentityState.Unknown, answer.State);
        Assert.Equal(0, _world.Writes);
        Assert.Equal((0, 1), (_world.Log.CountOf(RenewalCheckEvents.IdentityChanged), _world.Log.CountOf(RenewalCheckEvents.IdentityUnknown)));
    }

    [Fact]
    public async Task Changed_IsOneAlertRowAndOneLogEntry_HoweverOftenItIsAsked_AndNoRowOfTheFormerIdentityChanges()
    {
        var runState = PutRunState(FormerApp);
        var before = _world.Snapshot();

        for (var tick = 0; tick < 3; tick++)
            Assert.Equal(RenewalIdentityState.Changed, (await _world.Question.AskAsync(default)).State);

        var alert = Assert.Single(_world.Rows, r => r.Id != runState.Id);
        Assert.Equal(Column.IdentityAlertId(App), alert.Id);
        Assert.Equal((int)RenewalCheckRowKind.IdentityAlert, alert.GetAttributeValue<OptionSetValue>(Column.Kind).Value);
        Assert.Contains(before, _world.Snapshot(), StringComparison.Ordinal);
        var entry = Assert.Single(_world.Log.Entries);
        Assert.Equal((LogLevel.Error, 50570), (entry.Level, entry.Event.Id));
    }

    [Fact]
    public async Task AnotherIdentity_HasItsOwnAlert()
    {
        PutRunState(FormerApp);
        await _world.Question.AskAsync(default);
        _world.Identity = Guid.Parse("a0000000-0000-4000-8000-000000000003");

        await _world.Question.AskAsync(default);

        Assert.Equal(3, _world.Rows.Count);
        Assert.Equal(2, _world.Log.CountOf(RenewalCheckEvents.IdentityChanged));
    }

    [Fact]
    public async Task AnAlertRowThisIdentityDidNotCreate_DoesNotCountAsSaid_AndIsLeftAsItIs()
    {
        PutRunState(FormerApp);
        _world.Put(new Entity(Column.Table, Column.IdentityAlertId(App)), Person);
        var before = _world.Snapshot();

        await _world.Question.AskAsync(default);

        Assert.Equal(1, _world.Log.CountOf(RenewalCheckEvents.IdentityChanged));
        Assert.Equal(before, _world.Snapshot());
    }

    [Fact]
    public async Task AnAlertThatCannotBeKept_IsStillSaid_AndKeptByTheNextTick()
    {
        PutRunState(FormerApp);
        _world.WriteFault = new TimeoutException("no answer");
        Assert.Equal(RenewalIdentityState.Changed, (await _world.Question.AskAsync(default)).State);
        Assert.Equal(1, _world.Log.CountOf(RenewalCheckEvents.IdentityChanged));
        _world.WriteFault = null;

        await _world.Question.AskAsync(default);

        Assert.True(_world.Has(Column.IdentityAlertId(App)));
    }

    private Entity PutRunState(Guid by) =>
        _world.Put(new Entity(Column.Table, Column.RunStateId) { [Column.Kind] = new OptionSetValue((int)RenewalCheckRowKind.RunState) }, by);
}
