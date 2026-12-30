using System.Reflection;
using FluentAssertions;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 500b: the intake route (<see cref="EngineRunKind.Intake"/>) belongs to the create of a docket candidate. Every method of
/// <see cref="EngineEventWriter"/> that takes a route refuses it and writes nothing.
/// </summary>
public sealed class EngineEventWriterIntakeRouteTests
{
    private static readonly EngineRunRoute Intake = new(EngineRunKind.Intake, Guid.Parse("500b0000-0000-4000-8000-00000000a11a"));
    private static readonly DateOnly Day = new(2027, 1, 20);
    private static readonly EngineEventStamp Stamp = new(EventOutcomeTestData.RuleKey, "3", RulesReleaseFiles.ReleaseId, EventOutcomeTestData.ContentHash);

    private static readonly IReadOnlyDictionary<string, (string Code, Func<EngineEventWriter, Guid, Task<EngineEventWriteResult>> Call)> Methods =
        new Dictionary<string, (string, Func<EngineEventWriter, Guid, Task<EngineEventWriteResult>>)>
        {
            ["UpdateAsync/3"] = (EngineEventWriter.CloseRouteCode, (w, id) => w.UpdateAsync(Intake, new EngineEventUpdate(id, Stamp) { DueDate = Day }, CancellationToken.None)),
            ["CloseAsync/3"] = (EngineEventWriter.CloseRouteCode, (w, id) => w.CloseAsync(Intake, [new EngineEventUpdate(id, Stamp)], CancellationToken.None)),
            ["CloseAsync/4"] = (EngineEventWriter.CloseRouteCode, (w, id) => w.CloseAsync(Intake, [new EngineEventUpdate(id, Stamp)], null, CancellationToken.None)),
            ["MarkMissedAsync/3"] = (EngineEventWriter.MissRouteCode, (w, id) => w.MarkMissedAsync(Intake, new EngineEventMiss(id, Stamp, Day, Day), CancellationToken.None)),
            ["CloseByActionAsync/3"] = (EngineEventWriter.ActionCloseRouteCode,
                (w, id) => w.CloseByActionAsync(Intake, new EngineEventActionClose(id, Stamp, MissWorld.SourceAction, ContentCompletionOutcome.Completed, Day, 1), CancellationToken.None)),
            ["EndNoticeAsync/4"] = (EngineEventWriter.NoticeEndRouteCode, (w, id) => w.EndNoticeAsync(Intake,
                new EngineEventNoticeEnd(id, RightNoticeSamples.Never, MissWorld.Right, ContentCompletionOutcome.Completed, "sample.corrected", Day, 1), RightNoticeSamples.Kinds, CancellationToken.None)),
            ["ReplaceHeldChangesAsync/3"] = (EngineEventWriter.ReplaceRouteCode,
                (w, id) => w.ReplaceHeldChangesAsync(Intake, new EngineEventHeldReplacement(Stamp, MissWorld.SourceAction, id, EngineEventColumns.BaseDate), CancellationToken.None)),
            ["PlanHeldItemAgainAsync/3"] = (EngineEventWriter.HeldPlanRouteCode,
                (w, id) => w.PlanHeldItemAgainAsync(Intake, new EngineEventHeldPlan(id, Stamp, MissWorld.SourceAction, Guid.NewGuid(), "period:3/due", "1", null, [], NotApplied: false), CancellationToken.None)),
            ["SetNotAppliedTextAsync/3"] = (EngineEventWriter.HeldPlanRouteCode,
                (w, id) => w.SetNotAppliedTextAsync(Intake, new EngineEventNotAppliedText(id, Stamp.RuleKey, MissWorld.SourceAction, Guid.NewGuid(), "period:3/due", "1", Applies: true), CancellationToken.None)),
            ["ConfirmAsync/3"] = (EngineEventWriter.ConfirmRouteCode,
                (w, id) => w.ConfirmAsync(Intake, new EngineEventConfirm(id, Stamp, MissWorld.SourceAction, null!, MissWorld.Person) { ExpectedRightId = Guid.NewGuid() }, CancellationToken.None)),
        };

    public static TheoryData<string> Rows() => new(Methods.Keys);

    [Theory(DisplayName = "500b must-fire: this method of the engine writer refuses the intake route and writes nothing")]
    [MemberData(nameof(Rows))]
    public async Task EveryRouteMethod_RefusesTheIntakeRoute(string method)
    {
        var world = new MissWorld();
        var task = world.AddTask(Day, member: "period:3/due");

        var result = await Methods[method].Call(world.Writer(), task.Id);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Refused);
        result.ReasonCode.Should().Be(Methods[method].Code);
        world.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b: the rows above are every method of the engine writer that takes a route and writes")]
    public void TheRows_AreEveryRouteMethod() =>
        typeof(EngineEventWriter).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsPrivate && m.GetParameters().Any(p => p.ParameterType == typeof(EngineRunRoute)))
            .Select(m => $"{m.Name}/{m.GetParameters().Length}")
            .Should().BeEquivalentTo(Methods.Keys);
}
